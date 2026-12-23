// Engine: opens the browser with its own profile, hides its window and drives it over DevTools.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

static class Json
{
    static readonly JavaScriptSerializer S = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 500 };
    public static string ToJson(object o) { return S.Serialize(o); }
    public static object A(string s) { return S.DeserializeObject(s); }

    public static object Get(object o, string key)
    {
        var d = o as Dictionary<string, object>;
        object v;
        return d != null && d.TryGetValue(key, out v) ? v : null;
    }
    public static string Str(object o, string key) { return Convert.ToString(Get(o, key)) ?? ""; }
    public static double Num(object o, string key)
    {
        var v = Get(o, key);
        try { return v == null ? 0 : Convert.ToDouble(v); } catch { return 0; }
    }
    public static bool Bool(object o, string key) { var v = Get(o, key); return v is bool && (bool)v; }
    public static object[] AsArray(object o) { return o as object[] ?? new object[0]; }
}

// Connection to a tab. Calls are synchronous, one at a time.
class Cdp : IDisposable
{
    readonly ClientWebSocket ws = new ClientWebSocket();
    readonly object gate = new object();
    int id;
    public bool IsAlive { get { return ws.State == WebSocketState.Open; } }

    public Cdp(string url)
    {
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        if (!ws.ConnectAsync(new Uri(url), CancellationToken.None).Wait(5000))
            throw new Exception(Lang.T("The browser is not responding.", "El navegador no responde."));
    }

    public object Call(string method, object parameters, int timeoutMs)
    {
        lock (gate)
        {
            int myId = ++id;
            var msg = new Dictionary<string, object> { { "id", myId }, { "method", method }, { "params", parameters } };
            var bytes = Encoding.UTF8.GetBytes(Json.ToJson(msg));
            using (var cts = new CancellationTokenSource(timeoutMs))
            {
                ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cts.Token).GetAwaiter().GetResult();
                var buf = new byte[65536];
                while (true)
                {
                    var ms = new MemoryStream();
                    WebSocketReceiveResult r;
                    do
                    {
                        r = ws.ReceiveAsync(new ArraySegment<byte>(buf), cts.Token).GetAwaiter().GetResult();
                        if (r.MessageType == WebSocketMessageType.Close) throw new Exception(Lang.T("The browser was closed.", "Se cerro el navegador."));
                        ms.Write(buf, 0, r.Count);
                    } while (!r.EndOfMessage);
                    var o = Json.A(Encoding.UTF8.GetString(ms.ToArray()));
                    if ((int)Json.Num(o, "id") != myId) continue;
                    var err = Json.Get(o, "error");
                    if (err != null) throw new Exception(Json.Str(err, "message"));
                    return Json.Get(o, "result");
                }
            }
        }
    }

    public object Eval(string js, int timeoutMs)
    {
        var res = Call("Runtime.evaluate", new Dictionary<string, object> {
            { "expression", js }, { "awaitPromise", true }, { "returnByValue", true }, { "userGesture", true } }, timeoutMs);
        var ex = Json.Get(res, "exceptionDetails");
        if (ex != null)
        {
            var d = Json.Str(Json.Get(ex, "exception"), "description");
            throw new Exception(d == "" ? Json.Str(ex, "text") : d.Split('\n')[0]);
        }
        return Json.Get(Json.Get(res, "result"), "value");
    }

    public void Dispose() { try { ws.Dispose(); } catch { } }
}

static class BrowserHost
{
    public const string HomeUrl = "https://music.youtube.com/";
    public static readonly string Folder = DataFolder.Location;
    static readonly string ProfileFolder = DataPath(Folder, "profile-" + BaseName(Exe()), "perfil-" + BaseName(Exe())); // one profile per browser
    static readonly string PortFile = Path.Combine(ProfileFolder, "DevToolsActivePort");

    // Path of a data file or folder. Older versions used Spanish names: rename them once, or keep the old one while it is in use.
    public static string DataPath(string folder, string name, string oldName)
    {
        string path = Path.Combine(folder, name), old = Path.Combine(folder, oldName);
        try
        {
            if (File.Exists(path) || Directory.Exists(path)) return path;
            if (File.Exists(old)) File.Move(old, path);
            else if (Directory.Exists(old)) Directory.Move(old, path);
        }
        catch { return old; }
        return path;
    }

    // The default browser, if it is Chromium based (the only ones that can be driven this way).
    static string Exe()
    {
        const string https = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\";
        foreach (var key in new[] { @"UserChoiceLatest\ProgId", "UserChoice" })
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(https + key))
                using (var c = Registry.ClassesRoot.OpenSubKey(k.GetValue("ProgId") + @"\shell\open\command"))
                {
                    var exe = ((string)c.GetValue("")).Split('"')[1];
                    if (Array.IndexOf(new[] { "brave", "chrome", "msedge", "vivaldi" }, BaseName(exe)) >= 0 && File.Exists(exe)) return exe;
                }
            }
            catch { } // missing key or another format: try the next one
        foreach (var root in new[] { "ProgramFiles", "ProgramFiles(x86)", "LOCALAPPDATA" })
            foreach (var rel in new[] { @"BraveSoftware\Brave-Browser\Application\brave.exe", @"Google\Chrome\Application\chrome.exe", @"Microsoft\Edge\Application\msedge.exe" })
            {
                var b = Environment.GetEnvironmentVariable(root);
                if (b != null && File.Exists(Path.Combine(b, rel))) return Path.Combine(b, rel);
            }
        throw new Exception(Lang.T("Brave, Chrome, Edge or Vivaldi is required.", "Necesito Brave, Chrome, Edge o Vivaldi."));
    }

    static string BaseName(string exe) { return Path.GetFileNameWithoutExtension(exe).ToLowerInvariant(); }
    static Process Launch(string extra, bool minimized)
    {
        Directory.CreateDirectory(ProfileFolder);
        // Without this Brave reopens old tabs and they pile up. The sign-in is not stored here.
        try { Directory.Delete(Path.Combine(ProfileFolder, @"Default\Sessions"), true); } catch { }
        var args = "--user-data-dir=\"" + ProfileFolder + "\" --no-first-run --no-default-browser-check --disable-sync " +
                   "--disable-background-mode --hide-crash-restore-bubble " + extra;
        // UseShellExecute keeps the browser from inheriting the console and printing logs over the interface.
        return Process.Start(new ProcessStartInfo(Exe(), args) { UseShellExecute = true,
            WindowStyle = minimized ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal }); // minimized does not steal focus from the game
    }

    // Regular window, no remote control: the sign-in is only between the user and Google.
    public static void Login()
    {
        CloseBrowser();
        var a = Screen.PrimaryScreen.WorkingArea;
        int w = Math.Min(1000, a.Width), h = Math.Min(760, a.Height), x = a.X + (a.Width - w) / 2, y = a.Y + (a.Height - h) / 2;
        using (var p = Launch("--disable-features=msImplicitSignin --window-position=" + x + "," + y + " --window-size=" + w + "," + h + " --new-window " + HomeUrl, false))
        {
            // The profile remembers the player's off-screen position: if it shows up there, center it.
            for (int i = 0; i < 50 && !p.HasExited && !CenterWindow(p.Id, x, y, w, h); i++) Thread.Sleep(100);
            p.WaitForExit();
        }
    }

    // Deletes the browser profile, where the session lives. Settings are outside it and are kept.
    // It is renamed first, so it is all or nothing even if another ytm window opens the browser meanwhile.
    public static void Logout()
    {
        string old = ProfileFolder + ".old";
        DeleteFolder(old); // left over if an earlier attempt was cut short
        if (!Directory.Exists(ProfileFolder)) return;
        if (!Retry(() => { CloseBrowser(); Directory.Move(ProfileFolder, old); }))
            throw new Exception(Lang.T("Could not sign out: the browser is still in use. If the sign-in window is open, close it.", "No se pudo cerrar sesion: el navegador sigue en uso. Si quedo abierta la ventana de login, cierrala."));
        DeleteFolder(old);
    }

    static void DeleteFolder(string folder)
    {
        if (!Retry(() => { if (Directory.Exists(folder)) Directory.Delete(folder, true); }))
            throw new Exception(Lang.T("Could not delete everything. Delete this folder: ", "No se pudo borrar todo. Borra esta carpeta: ") + folder);
    }

    // The browser takes a moment to release its files after closing.
    static bool Retry(Action a)
    {
        for (int i = 0; i < 40; i++)
        {
            try { a(); return true; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Thread.Sleep(250);
        }
        return false;
    }

    static string Http(string path, int timeoutMs)
    {
        var port = File.ReadAllLines(PortFile)[0].Trim();
        var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + path);
        req.Timeout = timeoutMs; req.Proxy = null;
        using (var r = req.GetResponse())
        using (var sr = new StreamReader(r.GetResponseStream())) return sr.ReadToEnd();
    }

    public static Cdp Connect()
    {
        try
        {
            if (!File.Exists(PortFile)) return null;
            foreach (var t in Json.AsArray(Json.A(Http("/json/list", 1500))))
                if (Json.Str(t, "type") == "page" && Json.Str(t, "url").StartsWith(HomeUrl))
                    return new Cdp(Json.Str(t, "webSocketDebuggerUrl"));
        }
        catch { }
        return null;
    }

    public static bool IsOpen() { using (var c = Connect()) return c != null; }

    public static Cdp OpenBrowser()
    {
        var c = Connect();
        if (c != null) return c;
        CloseBrowser();
        try { File.Delete(PortFile); } catch { }
        // The page is never seen: without the GPU it takes about 90 MB less, and no more CPU.
        var p = Launch("--disable-gpu --disable-features=msImplicitSignin,SpareRendererForSitePerProcess --remote-debugging-port=0 --autoplay-policy=no-user-gesture-required " +
            "--disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows " +
            "--window-position=-32000,-32000 --window-size=1200,800 --no-startup-window", true);
        var clock = Stopwatch.StartNew(); bool movedAside = false, created = false;
        while (clock.ElapsedMilliseconds < 25000)
        {
            if (!movedAside) movedAside = MoveAside(p.Id);
            if (!created) created = CreateHiddenWindow();
            if (c == null) c = Connect();
            if (c != null && (movedAside || clock.ElapsedMilliseconds > 8000)) { WaitForPage(c); return c; }
            Thread.Sleep(40);
        }
        throw new Exception(Lang.T("The browser did not start. If the sign-in window is still open, close it.", "El navegador no arranco. Si quedo abierta la ventana de login, cierrala."));
    }

    // Asking for a "background" window keeps the browser from taking focus from the game at startup.
    static bool CreateHiddenWindow()
    {
        try
        {
            if (!File.Exists(PortFile)) return false;
            using (var b = new Cdp(Json.Str(Json.A(Http("/json/version", 1000)), "webSocketDebuggerUrl")))
                b.Call("Target.createTarget", new Dictionary<string, object> { { "url", HomeUrl }, { "newWindow", true }, { "background", true },
                    { "left", -32000 }, { "top", -32000 }, { "width", 1200 }, { "height", 800 } }, 5000);
            return true;
        }
        catch { return false; }
    }

    static void WaitForPage(Cdp c)
    {
        for (int i = 0; i < 150; i++)
        {
            try
            {
                if (Equals(c.Eval("(()=>{const a=document.querySelector('ytmusic-app');return !!(a&&a.networkManager&&document.getElementById('movie_player')&&document.querySelector('ytmusic-player-queue'))})()", 5000), true)) return;
            }
            catch { } // the context does not exist yet while the page loads
            Thread.Sleep(100);
        }
        throw new Exception(Lang.T("YouTube Music did not finish loading.", "YouTube Music no termino de cargar."));
    }

    public static void CloseBrowser()
    {
        try
        {
            if (!File.Exists(PortFile)) return;
            var url = Json.Str(Json.A(Http("/json/version", 1000)), "webSocketDebuggerUrl");
            using (var c = new Cdp(url)) c.Call("Browser.close", new Dictionary<string, object>(), 3000);
            // Gives it time to save the session and release the profile.
            for (int i = 0; i < 50; i++) { Thread.Sleep(100); Http("/json/version", 500); }
        }
        catch { }
        try { File.Delete(PortFile); } catch { }
    }

    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int n);

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr z, int x, int y, int w, int a, uint f);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetLong(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetLong(IntPtr h, int i, IntPtr v);
    static readonly string WindowFile = DataPath(ProfileFolder, "ytm-window", "ytm-ventana");

    // Chromium does not load audio in a page that was never visible. So the window starts
    // "visible" but off-screen and without a taskbar button.
    static bool MoveAside(int pid)
    {
        bool anyOf = false;
        EnumWindows((h, l) =>
        {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p == pid && IsWindowVisible(h))
            {
                ShowWindow(h, 0);
                long ex = GetLong(h, -20).ToInt64();
                SetLong(h, -20, new IntPtr((ex | 0x80) & ~0x40000L)); // TOOLWINDOW, no APPWINDOW
                SetWindowPos(h, IntPtr.Zero, -32000, -32000, 0, 0, 0x0001 | 0x0004 | 0x0010);
                ShowWindow(h, 4); // show without stealing focus
                SetWindowPos(h, IntPtr.Zero, -32000, -32000, 0, 0, 0x0001 | 0x0004 | 0x0010);
                File.WriteAllText(WindowFile, h.ToInt64().ToString());
                anyOf = true;
            }
            return true;
        }, IntPtr.Zero);
        return anyOf;
    }

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, int[] r);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

    static bool CenterWindow(int pid, int x, int y, int w, int tall)
    {
        bool anyOf = false;
        EnumWindows((h, l) =>
        {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p != pid || !IsWindowVisible(h)) return true;
            var r = new int[4]; GetWindowRect(h, r);
            if (r[2] - r[0] < 200) return true; // helper windows
            var centered = new System.Drawing.Point((r[0] + r[2]) / 2, (r[1] + r[3]) / 2);
            if (!Screen.PrimaryScreen.WorkingArea.Contains(centered)) SetWindowPos(h, IntPtr.Zero, x, y, w, tall, 0x0004);
            SetForegroundWindow(h);
            anyOf = true;
            return true;
        }, IntPtr.Zero);
        return anyOf;
    }

    // After the first playback it can be fully hidden, and stops using the GPU.
    public static void HideWindow()
    {
        try { ShowWindow(new IntPtr(long.Parse(File.ReadAllText(WindowFile))), 0); File.Delete(WindowFile); }
        catch { }
    }
}