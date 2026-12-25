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

    public static string NoBrowser { get { return Lang.T("A browser based on Chromium or Firefox is required, such as Chrome, Edge, Brave, Opera or Firefox.", "Necesito un navegador basado en Chromium o Firefox, como Chrome, Edge, Brave, Opera o Firefox.")
        + (mac ? "" : Lang.T(" The Snap and Flatpak versions do not work.", " Las versiones de Snap y Flatpak no sirven.")); } }
    // On macOS an app keeps running after its last window is closed.
    public static string SignInHint { get { return mac ? Lang.T("Sign in in the browser window, then quit that browser with Cmd+Q.", "Inicia sesion en la ventana del navegador y cierra ese navegador con Cmd+Q.")
        : Lang.T("Sign in in the browser window, then close it.", "Inicia sesion en la ventana del navegador y cierrala al terminar."); } }

    // Every installed browser based on Chromium or Firefox, the only ones that can be driven. The best known go first.
    public static List<Browser> FindBrowsers()
    {
        var found = new List<Browser>(); var targets = new HashSet<string>();
        foreach (var b in mac ? FindOnMac() : FindOnLinux())
        {
            if (!targets.Add(Target(b.Exe))) continue; // google-chrome and google-chrome-stable are the same
            if (found.Any(x => x.Id == b.Id)) b.Id = b.Name = Browsers.ToId(Path.GetFileName(Path.GetDirectoryName(Target(b.Exe)))); // the same file name in another folder
            if (found.All(x => x.Id != b.Id)) found.Add(b);
        }
        return found;
    }

    public static string BrowserName(string exe) { return Path.GetFileNameWithoutExtension(exe); }

    static Browser ToBrowser(string exe, string name) { var id = Browsers.ToId(name); return new Browser { Id = id, Name = id, Exe = exe, IsFirefox = IsFirefox(exe) }; }

    static string Target(string exe)
    {
        try { var t = File.ResolveLinkTarget(exe, true); return t == null ? exe : t.FullName; } catch (Exception) { return exe; }
    }

    // Every Firefox carries this file, and other programs made with its engine do not.
    public static bool IsFirefox(string exe) { return File.Exists(Path.Combine(Path.GetDirectoryName(Target(exe)), mac ? "../Resources/browser/omni.ja" : "browser/omni.ja")); }
    public static readonly string[] FirefoxSignInArgs = { };

    // Every Chromium carries this file. On macOS so does any Electron app, but its framework does not have the name of the app.
    public static bool IsChromium(string exe)
    {
        var folder = Path.GetDirectoryName(Target(exe));
        return File.Exists(mac ? Path.Combine(folder, "../Frameworks", Path.GetFileName(exe) + " Framework.framework/Resources/icudtl.dat") : Path.Combine(folder, "icudtl.dat"));
    }

    static IEnumerable<Browser> FindOnMac()
    {
        var names = new List<string> { "Google Chrome", "Brave Browser", "Microsoft Edge", "Vivaldi", "Opera", "Opera GX", "Chromium", "Firefox" };
        var folders = new[] { "/Applications", Path.Combine(home, "Applications") };
        foreach (var f in folders)
            try { names.AddRange(Directory.GetDirectories(f, "*.app").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n, StringComparer.Ordinal)); } catch (Exception) { } // no such folder
        foreach (var n in names.Distinct())
            foreach (var f in folders)
            {
                var folder = f + "/" + n + ".app/Contents/MacOS/";
                foreach (var exe in new[] { folder + n, folder + "firefox", folder + n.ToLowerInvariant() }) // the last two, for those based on Firefox
                    if (File.Exists(exe) && (IsChromium(exe) || IsFirefox(exe))) { yield return ToBrowser(exe, n); break; }
            }
    }

    static IEnumerable<Browser> FindOnLinux()
    {
        var names = new List<string> { "google-chrome-stable", "google-chrome", "brave-browser-stable", "brave-browser", "brave", "microsoft-edge-stable", "microsoft-edge", "vivaldi-stable", "vivaldi", "opera", "opera-gx", "chromium", "chromium-browser", "firefox", "firefox-esr", "librewolf", "waterfox", "zen-browser" };
        var known = names.ToArray();
        var preferred = DefaultBrowser(); // "google-chrome.desktop" and the like
        if (preferred != "") names.Insert(0, preferred);
        names.AddRange(BrowsersInMenu());
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Where(f => f != "" && !f.StartsWith("/snap/")).ToArray(); // a snap cannot use ~/.ytm
        foreach (var n in names.Distinct())
            foreach (var f in n.StartsWith("/") ? new[] { "/" } : folders)
            {
                var exe = Path.Combine(f, n);
                if (!File.Exists(exe) || IsSnapLauncher(exe) || !known.Contains(n) && !IsChromium(exe) && !IsFirefox(exe)) continue; // some distributions start them with a script kept elsewhere
                var b = ToBrowser(exe, BrowserName(exe)); b.IsDefault = n == preferred;
                if (Array.IndexOf(known, n) >= Array.IndexOf(known, "firefox")) b.IsFirefox = true;
                yield return b;
                break;
            }
    }

    // Programs of the desktop menu that open web pages.
    static List<string> BrowsersInMenu()
    {
        var found = new List<string>();
        foreach (var folder in new[] { Path.Combine(home, ".local/share/applications"), "/usr/local/share/applications", "/usr/share/applications" })
            try
            {
                foreach (var file in Directory.GetFiles(folder, "*.desktop").OrderBy(f => f, StringComparer.Ordinal))
                {
                    var lines = File.ReadAllLines(file);
                    var exec = lines.FirstOrDefault(l => l.StartsWith("Exec="));
                    if (exec != null && lines.Any(l => l.StartsWith("MimeType=") && l.Contains("x-scheme-handler/https"))) found.Add(exec.Substring(5).Trim().TrimStart('"').Split('"', ' ')[0]);
                }
            }
            catch (Exception) { } // no such folder
        return found.Where(f => f != "").ToList();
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

    // The browser leaves a link that ends in its process id while it uses the profile: "host-123", or "address:+123" in Firefox.
    public static bool IsInUse(string profile)
    {
        try
        {
            var target = new FileInfo(Path.Combine(profile, "SingletonLock")).LinkTarget ?? new FileInfo(Path.Combine(profile, "lock")).LinkTarget;
            int pid;
            if (target == null || !int.TryParse(target.Substring(target.LastIndexOfAny(new[] { '-', '+' }) + 1), out pid)) return false;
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
