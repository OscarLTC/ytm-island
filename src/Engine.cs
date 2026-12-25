// Engine: opens the browser with its own profile, hides its window and drives it over DevTools. Firefox.cs has what is different there.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;

static class Json
{
    public static string ToJson(object o) { return Platform.ToJson(o); }
    public static object A(string s) { return Platform.ParseJson(s); }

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

// The page that plays the music, in either family of browsers.
abstract class Page : IDisposable
{
    public abstract bool IsAlive { get; }
    public abstract object Eval(string js, int timeoutMs);
    public abstract void Dispose();
}

// Connection to a tab. Calls are synchronous, one at a time.
class Cdp : Page
{
    readonly ClientWebSocket ws = new ClientWebSocket();
    readonly object gate = new object();
    int id;
    public override bool IsAlive { get { return ws.State == WebSocketState.Open; } }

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

    public override object Eval(string js, int timeoutMs)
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

    public override void Dispose() { try { ws.Dispose(); } catch { } }
}

static class BrowserHost
{
    public static readonly string Folder = DataFolder.Location;
    static string exe;
    static bool isFirefox;
    public static string ProfileFolder { get; private set; } // one profile per browser
    static string PortFile { get { return Path.Combine(ProfileFolder, "DevToolsActivePort"); } }

    static BrowserHost() { ReadChoice(); }

    // Another ytm window may have chosen a different browser.
    static void ReadChoice()
    {
        var b = Browsers.Current; string id = b == null ? "" : b.Id;
        exe = b == null ? null : b.Exe;
        isFirefox = b != null && b.IsFirefox;
        ProfileFolder = DataPath(Folder, "profile-" + id, "perfil-" + id);
    }

    // The music of the previous one is closed. Each browser has its own session.
    public static void UseBrowser(string idOrPath)
    {
        ReadChoice();
        CloseBrowser();
        Browsers.Choose(idOrPath);
        ReadChoice();
    }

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

    static Process Launch(bool visible, params string[] extra)
    {
        if (exe == null) throw new Exception(Platform.NoBrowser);
        Directory.CreateDirectory(ProfileFolder);
        if (isFirefox) return Platform.StartBrowser(exe, Firefox.Arguments(ProfileFolder, visible), visible);
        // Without this Brave reopens old tabs and they pile up. The sign-in is not stored here.
        try { Directory.Delete(Path.Combine(ProfileFolder, "Default", "Sessions"), true); } catch { }
        var args = new List<string> { "--user-data-dir=" + ProfileFolder, "--no-first-run", "--no-default-browser-check", "--disable-sync",
            "--disable-background-mode", "--hide-crash-restore-bubble",
            "--disable-splash-screen" }; // the logo Opera GX shows for two seconds, over everything
        args.AddRange(extra);
        return Platform.StartBrowser(exe, args, visible);
    }

    // Regular window, no remote control: the sign-in is only between the user and Google.
    public static void Login()
    {
        ReadChoice();
        CloseBrowser();
        var r = Platform.SignInWindow();
        using (var p = Launch(true, "--disable-features=msImplicitSignin", "--window-position=" + r[0] + "," + r[1], "--window-size=" + r[2] + "," + r[3], "--new-window", Provider.Current.HomeUrl))
        {
            Platform.ShowSignIn(p, r);
            p.WaitForExit();
        }
    }

    // Deletes the browser profile, where the session lives. Settings are outside it and are kept.
    // It is renamed first, so it is all or nothing even if another ytm window opens the browser meanwhile.
    public static void Logout()
    {
        ReadChoice();
        string old = ProfileFolder + ".old";
        DeleteFolder(old); // left over if an earlier attempt was cut short
        if (!Directory.Exists(ProfileFolder)) return;
        if (!Retry(() => { CloseBrowser(); if (Platform.IsInUse(ProfileFolder)) throw new IOException(); Directory.Move(ProfileFolder, old); }))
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

    // Vivaldi replaces the tab while it starts, and leaves it blank if something is already connected to it.
    // The title is empty until the final page begins to load, so wait for it unless the browser had already started.
    public static Page Connect(bool started = true)
    {
        if (started) ReadChoice();
        if (isFirefox) return Firefox.Connect(ProfileFolder);
        try
        {
            if (!File.Exists(PortFile)) return null;
            foreach (var t in Json.AsArray(Json.A(Http("/json/list", 1500))))
                if (Json.Str(t, "type") == "page" && Json.Str(t, "url").StartsWith(Provider.Current.HomeUrl) && (started || Json.Str(t, "title") != ""))
                    return new Cdp(Json.Str(t, "webSocketDebuggerUrl"));
        }
        catch { }
        return null;
    }

    public static bool IsOpen() { using (var c = Connect()) return c != null; }

    public static Page OpenBrowser()
    {
        var c = Connect();
        if (c != null) return c;
        CloseBrowser();
        if (isFirefox) return OpenFirefox();
        try { File.Delete(PortFile); } catch { }
        // The page is never seen: without the GPU it takes about 90 MB less, and no more CPU.
        var args = new List<string> { "--disable-gpu", "--disable-features=msImplicitSignin,SpareRendererForSitePerProcess", "--remote-debugging-port=0",
            "--autoplay-policy=no-user-gesture-required", "--disable-background-timer-throttling", "--disable-renderer-backgrounding",
            "--disable-backgrounding-occluded-windows", "--window-size=1200,800" };
        args.AddRange(Platform.HiddenArgs);
        var p = Launch(false, args.ToArray());
        var clock = Stopwatch.StartNew(); bool movedAside = false, created = Platform.WindowOptions == null;
        while (clock.ElapsedMilliseconds < 25000)
        {
            if (!movedAside) movedAside = Platform.MoveAside(p.Id);
            if (!created) created = CreateHiddenWindow();
            if (c == null) c = Connect(false);
            if (c != null && (movedAside || clock.ElapsedMilliseconds > 8000)) { WaitForPage(c); Platform.PageReady((Cdp)c); return c; }
            Thread.Sleep(40);
        }
        throw new Exception(DidNotStart);
    }

    static string DidNotStart { get { return Lang.T("The browser did not start. If the sign-in window is still open, close it.", "El navegador no arranco. Si quedo abierta la ventana de login, cierrala."); } }

    static Page OpenFirefox()
    {
        Launch(false).Dispose();
        for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 25000; Thread.Sleep(100))
        {
            var page = Connect(false);
            if (page != null) { WaitForPage(page); return page; }
        }
        throw new Exception(DidNotStart);
    }

    static bool CreateHiddenWindow()
    {
        try
        {
            if (!File.Exists(PortFile)) return false;
            using (var b = new Cdp(Json.Str(Json.A(Http("/json/version", 1000)), "webSocketDebuggerUrl")))
            {
                var what = new Dictionary<string, object>(Platform.WindowOptions) { { "url", Provider.Current.HomeUrl }, { "newWindow", true } };
                b.Call("Target.createTarget", what, 5000);
            }
            return true;
        }
        catch { return false; }
    }

    static void WaitForPage(Page c)
    {
        for (int i = 0; i < 150; i++)
        {
            try
            {
                if (Equals(c.Eval(Provider.Current.ReadyCheck, 5000), true)) return;
            }
            catch { } // the context does not exist yet while the page loads
            Thread.Sleep(100);
        }
        throw new Exception(Lang.T(Provider.Current.Name + " did not finish loading.", Provider.Current.Name + " no termino de cargar."));
    }

    public static void CloseBrowser()
    {
        if (isFirefox) { Firefox.Close(ProfileFolder); return; }
        try
        {
            if (!File.Exists(PortFile)) return;
            var url = Json.Str(Json.A(Http("/json/version", 1000)), "webSocketDebuggerUrl");
            using (var c = new Cdp(url)) c.Call("Browser.close", new Dictionary<string, object>(), 3000);
            // Gives it time to save the session and release the profile.
            for (int i = 0; i < 50; i++) { Thread.Sleep(100); Http("/json/version", 500); }
        }
        catch { }
        for (int i = 0; i < 50 && File.Exists(PortFile) && Platform.IsInUse(ProfileFolder); i++) Thread.Sleep(100);
        try { File.Delete(PortFile); } catch { }
    }
}
