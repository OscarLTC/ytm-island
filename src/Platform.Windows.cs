// Everything that depends on Windows, apart from the island. Platform.Unix.cs has the same members for macOS and Linux.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

static class Platform
{
    static readonly JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 500 };
    public static string ToJson(object o) { return serializer.Serialize(o); }
    public static object ParseJson(string s) { return serializer.DeserializeObject(s); }

    public static string SystemLanguage { get { return System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName; } }

    // ---------- Browser ----------

    public static string NoBrowser { get { return Lang.T("Brave, Chrome, Edge, Vivaldi, Opera or Chromium is required.", "Necesito Brave, Chrome, Edge, Vivaldi, Opera o Chromium."); } }
    public static string SignInHint { get { return Lang.T("Sign in in the browser window, then close it.", "Inicia sesion en la ventana del navegador y cierrala al terminar."); } }

    // The default browser, if it is Chromium based (the only ones that can be driven this way).
    public static string FindBrowser()
    {
        const string https = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\";
        foreach (var key in new[] { @"UserChoiceLatest\ProgId", "UserChoice" })
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(https + key))
                using (var c = Registry.ClassesRoot.OpenSubKey(k.GetValue("ProgId") + @"\shell\open\command"))
                {
                    var exe = ((string)c.GetValue("")).Split('"')[1];
                    // Older versions of Opera register a launcher that closes at once: the browser is next to it.
                    if (Path.GetFileName(exe).ToLowerInvariant() == "launcher.exe") exe = Path.Combine(Path.GetDirectoryName(exe), "opera.exe");
                    if (Array.IndexOf(new[] { "brave", "chrome", "msedge", "vivaldi", "opera" }, Path.GetFileNameWithoutExtension(exe).ToLowerInvariant()) >= 0 && File.Exists(exe)) return exe;
                }
            }
            catch { } // missing key or another format: try the next one
        // Edge goes last: it comes with Windows, so nothing after it would ever be used.
        foreach (var rel in new[] { @"BraveSoftware\Brave-Browser\Application\brave.exe", @"Google\Chrome\Application\chrome.exe", @"Vivaldi\Application\vivaldi.exe",
            @"Programs\Opera\opera.exe", @"Opera\opera.exe", @"Programs\Opera GX\opera.exe", @"Opera GX\opera.exe", @"Chromium\Application\chrome.exe", @"Microsoft\Edge\Application\msedge.exe" })
            foreach (var root in new[] { "ProgramFiles", "ProgramFiles(x86)", "LOCALAPPDATA" })
            {
                var b = Environment.GetEnvironmentVariable(root);
                if (b != null && File.Exists(Path.Combine(b, rel))) return Path.Combine(b, rel);
            }
        return null;
    }

    // Names its profile. Chromium uses the same file name as Chrome, and every edition of Opera is opera.exe: the folder tells them apart.
    public static string BrowserName(string exe)
    {
        string name = Path.GetFileNameWithoutExtension(exe);
        if (name.ToLowerInvariant() == "opera") return Path.GetFileName(Path.GetDirectoryName(exe));
        return exe.IndexOf(@"\Chromium\", StringComparison.OrdinalIgnoreCase) >= 0 ? "chromium" : name;
    }

    // The hidden page is a real window, created through DevTools and moved off the screen.
    public static readonly string[] HiddenArgs = { "--window-position=-32000,-32000", "--no-startup-window" };
    // Asking for a "background" window keeps the browser from taking focus from the game at startup.
    public static readonly Dictionary<string, object> WindowOptions = new Dictionary<string, object> { { "background", true }, { "left", -32000 }, { "top", -32000 }, { "width", 1200 }, { "height", 800 } };

    public static void PageReady(Cdp c) { } // hidden later, by HideWindow

    public static Process StartBrowser(string exe, List<string> args, bool visible)
    {
        focusedBefore = GetForegroundWindow();
        // UseShellExecute keeps the browser from inheriting the console and printing logs over the interface.
        return Process.Start(new ProcessStartInfo(exe, string.Join(" ", args.Select(a => a.Contains(" ") ? "\"" + a + "\"" : a))) { UseShellExecute = true,
            WindowStyle = visible ? ProcessWindowStyle.Normal : ProcessWindowStyle.Minimized }); // minimized does not steal focus from the game
    }

    // Its files are locked while it runs, so moving the folder already fails.
    public static bool IsInUse(string profile) { return false; }

    // x, y, width and height of the sign-in window.
    public static int[] SignInWindow()
    {
        var a = Screen.PrimaryScreen.WorkingArea;
        int w = Math.Min(1000, a.Width), h = Math.Min(760, a.Height);
        return new[] { a.X + (a.Width - w) / 2, a.Y + (a.Height - h) / 2, w, h };
    }

    // The profile remembers the player's off-screen position: if it shows up there, center it.
    public static void ShowSignIn(Process p, int[] r)
    {
        for (int i = 0; i < 50 && !p.HasExited && !CenterWindow(p.Id, r[0], r[1], r[2], r[3]); i++) Thread.Sleep(100);
    }

    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int n);

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr z, int x, int y, int w, int a, uint f);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetLong(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetLong(IntPtr h, int i, IntPtr v);
    static string WindowFile { get { return BrowserHost.DataPath(BrowserHost.ProfileFolder, "ytm-window", "ytm-ventana"); } }

    // Chromium does not load audio in a page that was never visible. So the window starts
    // "visible" but off-screen and without a taskbar button.
    public static bool MoveAside(int pid)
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
                // Opera takes the focus even for a background window: without this, the keyboard goes to a window nobody sees.
                if (GetForegroundWindow() == h) SetForegroundWindow(focusedBefore);
                File.WriteAllText(WindowFile, h.ToInt64().ToString());
                anyOf = true;
            }
            return true;
        }, IntPtr.Zero);
        return anyOf;
    }

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, int[] r);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    static IntPtr focusedBefore; // the window in use when the browser was started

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

    // ---------- Island ----------

    public static readonly bool HasIsland = true;
    public static void OpenIsland() { Mini.Launch(); }
    public static void RunIsland(bool atStartup) { Mini.RunCard(atStartup); }
    public static bool WakeIsland(string command) { return Mini.WakeFor(command); }

    // Exists while a terminal player is open. It needs the browser, so the island does not close it meanwhile.
    static Mutex terminalOpen;
    static readonly string TerminalMutex = "ytm terminal " + BrowserHost.Folder.Replace("\\", "/").ToLowerInvariant();
    public static void MarkTerminalOpen() { terminalOpen = new Mutex(false, TerminalMutex); }
    public static bool IsTerminalOpen()
    {
        Mutex m;
        if (!Mutex.TryOpenExisting(TerminalMutex, out m)) return false;
        m.Dispose();
        return true;
    }

    // ---------- Terminal ----------

    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int n);
    [DllImport("kernel32.dll")] static extern bool GetConsoleMode(IntPtr h, out uint m);
    [DllImport("kernel32.dll")] static extern bool SetConsoleMode(IntPtr h, uint m);
    public static void EnableAnsi() { var h = GetStdHandle(-11); uint m; if (GetConsoleMode(h, out m)) SetConsoleMode(h, m | 4 | 8); }
}
