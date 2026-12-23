// Everything that depends on macOS or Linux. It has the same members as Platform.Windows.cs.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

static class Platform
{
    static readonly bool mac = OperatingSystem.IsMacOS();
    static readonly string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    // ---------- JSON ----------

    public static object ParseJson(string s) { using (var d = JsonDocument.Parse(s, new JsonDocumentOptions { MaxDepth = 500 })) return ToObject(d.RootElement); }

    static object ToObject(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                var d = new Dictionary<string, object>();
                foreach (var p in e.EnumerateObject()) d[p.Name] = ToObject(p.Value);
                return d;
            case JsonValueKind.Array: return e.EnumerateArray().Select(ToObject).ToArray();
            case JsonValueKind.String: return e.GetString();
            case JsonValueKind.Number: return e.GetDouble();
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            default: return null;
        }
    }

    // Written by hand: the usual serializer needs reflection, which is not available in a trimmed program.
    public static string ToJson(object o)
    {
        if (o == null) return "null";
        if (o is string) return "\"" + JsonEncodedText.Encode((string)o) + "\"";
        if (o is bool) return (bool)o ? "true" : "false";
        var d = o as Dictionary<string, object>;
        if (d != null) return "{" + string.Join(",", d.Select(p => ToJson(p.Key) + ":" + ToJson(p.Value))) + "}";
        var l = o as IEnumerable;
        if (l != null) return "[" + string.Join(",", l.Cast<object>().Select(ToJson)) + "]";
        return Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture); // numbers
    }

    // The program does not carry culture data, so the language comes from the terminal's environment.
    public static string SystemLanguage
    {
        get
        {
            var l = new[] { "LC_ALL", "LC_MESSAGES", "LANG" }.Select(Environment.GetEnvironmentVariable).FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? "";
            return l.Split('_', '.')[0].ToLowerInvariant();
        }
    }

    // ---------- Browser ----------

    public static string NoBrowser { get { return mac ? Lang.T("Brave, Chrome, Edge, Vivaldi, Opera or Chromium is required.", "Necesito Brave, Chrome, Edge, Vivaldi, Opera o Chromium.")
        : Lang.T("Brave, Chrome, Edge, Vivaldi, Opera or Chromium is required. The Snap and Flatpak versions do not work.", "Necesito Brave, Chrome, Edge, Vivaldi, Opera o Chromium. Las versiones de Snap y Flatpak no sirven."); } }
    // On macOS an app keeps running after its last window is closed.
    public static string SignInHint { get { return mac ? Lang.T("Sign in in the browser window, then quit that browser with Cmd+Q.", "Inicia sesion en la ventana del navegador y cierra ese navegador con Cmd+Q.")
        : Lang.T("Sign in in the browser window, then close it.", "Inicia sesion en la ventana del navegador y cierrala al terminar."); } }

    public static string FindBrowser() { return mac ? FindOnMac() : FindOnLinux(); }

    public static string BrowserName(string exe) { return Path.GetFileNameWithoutExtension(exe); } // names its profile

    static string FindOnMac()
    {
        foreach (var n in new[] { "Google Chrome", "Brave Browser", "Microsoft Edge", "Vivaldi", "Opera", "Opera GX", "Chromium" })
            foreach (var root in new[] { "/Applications", Path.Combine(home, "Applications") })
            {
                var exe = root + "/" + n + ".app/Contents/MacOS/" + n;
                if (File.Exists(exe)) return exe;
            }
        return null;
    }

    static string FindOnLinux()
    {
        var names = new List<string> { "google-chrome-stable", "google-chrome", "brave-browser-stable", "brave-browser", "brave", "microsoft-edge-stable", "microsoft-edge", "vivaldi-stable", "vivaldi", "opera", "opera-gx", "chromium", "chromium-browser" };
        var preferred = DefaultBrowser(); // "google-chrome.desktop" and the like
        if (names.Contains(preferred)) names.Insert(0, preferred);
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Where(f => f != "" && !f.StartsWith("/snap/")).ToArray(); // a snap cannot use ~/.ytm
        foreach (var n in names)
            foreach (var f in folders)
            {
                var exe = Path.Combine(f, n);
                if (File.Exists(exe) && !IsSnapLauncher(exe)) return exe;
            }
        return null;
    }

    // Ubuntu's chromium-browser is a short script that opens the snap.
    static bool IsSnapLauncher(string exe)
    {
        try { return new FileInfo(exe).Length < 10000 && File.ReadAllText(exe).Contains("/snap/bin/"); } catch { return false; }
    }

    static string DefaultBrowser()
    {
        try
        {
            using (var p = Process.Start(new ProcessStartInfo("xdg-settings", "get default-web-browser") { RedirectStandardOutput = true, RedirectStandardError = true }))
            {
                if (!p.WaitForExit(2000)) { p.Kill(); return ""; }
                return p.StandardOutput.ReadToEnd().Trim().Replace(".desktop", "");
            }
        }
        catch { return ""; } // not installed
    }

    // The hidden page is a real window that is minimized once loaded: off-screen positions are not possible on Wayland
    // or macOS, and YouTube Music does not open in a browser without windows.
    public static readonly string[] HiddenArgs = { "--window-position=80,60", Provider.Current.HomeUrl };
    public static readonly Dictionary<string, object> WindowOptions = null; // it opens with the page, not through DevTools
    public static bool MoveAside(int pid) { return true; }
    public static void HideWindow() { }

    // Chromium does not load audio in a hidden page unless it is already playing something: silence, until the first song starts.
    public static void PageReady(Cdp c)
    {
        var id = Json.Get(c.Call("Browser.getWindowForTarget", new Dictionary<string, object>(), 5000), "windowId");
        try { c.Eval("(async()=>{const n=8000,b=new DataView(new ArrayBuffer(44+n)),w=(i,s)=>[...s].forEach((x,k)=>b.setUint8(i+k,x.charCodeAt(0)));" +
            "w(0,'RIFF');b.setUint32(4,36+n,true);w(8,'WAVEfmt ');b.setUint32(16,16,true);b.setUint16(20,1,true);b.setUint16(22,1,true);b.setUint32(24,8000,true);b.setUint32(28,8000,true);" +
            "b.setUint16(32,1,true);b.setUint16(34,8,true);w(36,'data');b.setUint32(40,n,true);for(let i=0;i<n;i++)b.setUint8(44+i,128);" +
            "const a=window.__silence=new Audio(URL.createObjectURL(new Blob([b],{type:'audio/wav'})));a.loop=true;document.addEventListener('playing',e=>{if(e.target!==a)a.pause()},true);await a.play();await new Promise(r=>setTimeout(r,100));return true})()", 5000); }
        catch (Exception) { return; } // leave it in sight rather than without sound
        c.Call("Browser.setWindowBounds", new Dictionary<string, object> { { "windowId", id }, { "bounds", new Dictionary<string, object> { { "windowState", "minimized" } } } }, 5000);
    }

    // In its own session and without output, so it does not write over the interface and survives closing the terminal.
    public static Process StartBrowser(string exe, List<string> args, bool visible)
    {
        var i = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        i.ArgumentList.Add("-c");
        i.ArgumentList.Add(mac ? "exec perl -MPOSIX -e 'setsid(); exec @ARGV' \"$@\" </dev/null >/dev/null 2>&1" : "exec setsid \"$@\" </dev/null >/dev/null 2>&1");
        i.ArgumentList.Add("sh"); i.ArgumentList.Add(exe);
        foreach (var a in args) i.ArgumentList.Add(a);
        return Process.Start(i);
    }

    // The browser leaves a link that ends in its process id while it uses the profile.
    public static bool IsInUse(string profile)
    {
        try
        {
            var target = new FileInfo(Path.Combine(profile, "SingletonLock")).LinkTarget;
            int pid;
            if (target == null || !int.TryParse(target.Substring(target.LastIndexOf('-') + 1), out pid)) return false;
            using (var p = Process.GetProcessById(pid)) return !p.HasExited;
        }
        catch { return false; } // no lock, or left over by a browser that is gone
    }

    public static int[] SignInWindow() { return new[] { 80, 60, 1000, 760 }; }
    public static void ShowSignIn(Process p, int[] r) { }

    // ---------- Island ----------

    public static readonly bool HasIsland = false;
    public static void OpenIsland() { }
    public static void RunIsland(bool atStartup) { }
    public static bool WakeIsland(string command) { return false; }
    public static void MarkTerminalOpen() { }

    public static void EnableAnsi() { } // always on
}
