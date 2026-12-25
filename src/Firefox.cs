// Firefox and the browsers based on it. They have no DevTools port, so they are driven by Marionette, the remote control Firefox has built in.
// They run without any window ("headless"), so there is nothing to hide.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;

// Marionette serves one client at a time, and the island and the terminal share the browser.
// So every call opens its own connection, which takes a few milliseconds, and waits for its turn.
class Marionette : Page
{
    readonly string portFile;
    readonly int port;
    bool lost;

    public Marionette(string portFile)
    {
        this.portFile = portFile;
        port = ReadPort();
    }

    int ReadPort() { return int.Parse(File.ReadAllText(portFile).Trim()); }

    public override bool IsAlive { get { try { return !lost && ReadPort() == port; } catch (Exception) { return false; } } }

    // Same rules as in DevTools: the value of the last expression, once its promise is done.
    const string Script = "const done=arguments[1],fail=e=>done({error:String(e&&e.message||e)});" +
        "try{Promise.resolve((0,eval)(arguments[0])).then(value=>done({value}),fail)}catch(e){fail(e)}";

    public override object Eval(string js, int timeoutMs)
    {
        return Use(timeoutMs, (c, pid) =>
        {
            var r = Json.Get(c.Call("WebDriver:ExecuteAsyncScript", new Dictionary<string, object> {
                { "script", Script }, { "args", new object[] { js } }, { "newSandbox", false }, { "sandbox", null }, { "scriptTimeout", timeoutMs } }), "value");
            var error = Json.Get(r, "error");
            if (error != null) throw new Exception(error.ToString());
            return Json.Get(r, "value");
        });
    }

    // Returns the process id of the browser, which is still closing.
    public int Quit()
    {
        return (int)Use(5000, (c, pid) => { c.Call("Marionette:Quit", new Dictionary<string, object> { { "flags", new object[] { "eForceQuit" } } }); return pid; });
    }

    object Use(int timeoutMs, Func<Connection, int, object> action)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            Connection c;
            try { c = new Connection(port, timeoutMs); }
            catch (Exception) { lost = true; throw new Exception(Lang.T("The browser was closed.", "Se cerro el navegador.")); }
            using (c)
            {
                int pid;
                if (c.StartSession(out pid)) return action(c, pid);
            }
            // Another client may be waiting for a search, so this can take a while.
            if (clock.ElapsedMilliseconds > 20000) throw new Exception(Lang.T("The browser is not responding.", "El navegador no responde."));
            Thread.Sleep(15);
        }
    }

    public override void Dispose() { }

    // Messages are JSON after their length in bytes: 21:[0,1,"Command",{...}]
    class Connection : IDisposable
    {
        readonly TcpClient tcp = new TcpClient();
        readonly Stream stream;
        int id;

        public Connection(int port, int timeoutMs)
        {
            try
            {
                tcp.Connect("127.0.0.1", port);
                tcp.NoDelay = true;
                tcp.ReceiveTimeout = timeoutMs + 2000; // the script has its own limit, and says so
                stream = new BufferedStream(tcp.GetStream(), 65536);
            }
            catch (Exception) { tcp.Close(); throw; }
        }

        // False if another client has the browser. The session ends with the connection, even if this program is killed.
        public bool StartSession(out int pid)
        {
            pid = 0;
            try { Read(); } // its greeting
            catch (IOException) { return false; }
            object r;
            try { r = Call("WebDriver:NewSession", new Dictionary<string, object>()); }
            catch (IOException) { return false; }
            catch (Exception e) { if (e.Message.Contains("active session")) return false; throw; }
            pid = (int)Json.Num(Json.Get(r, "capabilities"), "moz:processID");
            return true;
        }

        public object Call(string command, Dictionary<string, object> parameters)
        {
            var body = Encoding.UTF8.GetBytes(Json.ToJson(new object[] { 0, ++id, command, parameters }));
            var length = Encoding.ASCII.GetBytes(body.Length + ":");
            var message = length.Concat(body).ToArray();
            tcp.GetStream().Write(message, 0, message.Length);
            var answer = Json.AsArray(Json.A(Read())); // [1, id, error, result]
            if (answer[2] != null) throw new Exception(Json.Str(answer[2], "message").Split('\n')[0]);
            return answer[3];
        }

        string Read()
        {
            int length = 0, b;
            while ((b = stream.ReadByte()) != ':')
            {
                if (b < 0) throw new EndOfStreamException();
                length = length * 10 + b - '0';
            }
            var data = new byte[length];
            for (int i = 0, n; i < length; i += n) if ((n = stream.Read(data, i, length - i)) == 0) throw new EndOfStreamException();
            return Encoding.UTF8.GetString(data);
        }

        public void Dispose() { tcp.Close(); }
    }
}

static class Firefox
{
    public static string PortFile(string profile) { return Path.Combine(profile, "MarionetteActivePort"); }

    // Firefox reads this file from the profile every time it starts.
    static readonly string[] Settings = {
        "\"marionette.port\", 0", // any free one
        "\"media.autoplay.default\", 0", "\"media.autoplay.blocking_policy\", 0",
        "\"browser.shell.checkDefaultBrowser\", false", "\"browser.aboutwelcome.enabled\", false", "\"zen.welcome-screen.seen\", true",
        "\"startup.homepage_welcome_url\", \"\"", "\"browser.startup.homepage_override.mstone\", \"ignore\"", // no welcome or "what's new" page
        "\"datareporting.policy.dataSubmissionEnabled\", false",
        "\"browser.startup.page\", 0", "\"browser.sessionstore.resume_from_crash\", false", "\"toolkit.startup.max_resumed_crashes\", -1", // no old tabs and no safe mode after a power cut
        "\"privacy.sanitize.sanitizeOnShutdown\", false" // LibreWolf would sign out every time it closes
    };

    public static List<string> Arguments(string profile, bool visible)
    {
        File.WriteAllLines(Path.Combine(profile, "user.js"), Settings.Select(s => "user_pref(" + s + ");"));
        var args = new List<string> { "-no-remote", "-profile", profile };
        args.AddRange(visible ? Platform.FirefoxSignInArgs : new[] { "-headless", "-marionette" });
        if (visible) args.Add("-new-window"); // otherwise Zen opens it in a small second window
        args.Add(Provider.Current.HomeUrl);
        return args;
    }

    // Null if it is closed, or its page is not there yet.
    public static Page Connect(string profile)
    {
        var file = PortFile(profile);
        if (!File.Exists(file)) return null;
        try
        {
            var page = new Marionette(file);
            return Convert.ToString(page.Eval("location.href", 3000)).StartsWith(Provider.Current.HomeUrl) ? page : null;
        }
        catch (Exception) { return null; }
    }

    public static void Close(string profile)
    {
        var file = PortFile(profile);
        try
        {
            if (!File.Exists(file)) return;
            // Gives it time to save the session and release the profile.
            using (var p = Process.GetProcessById(new Marionette(file).Quit())) p.WaitForExit(10000);
        }
        catch (Exception) { } // already closed
        try { File.Delete(file); } catch (Exception) { }
    }
}
