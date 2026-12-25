// Floating island: "ytm mini". A pill on a screen edge that opens when the mouse is over it,
// with a panel to search and pick songs. It only takes focus when you type in the search box.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

// Critically damped spring: fast, no bounce, and the same pace at 60 or 144 Hz.
struct Spring
{
    public float X, V;
    public bool Advance(float target, float dt, float smoothing, float epsilon)
    {
        float w = 2f / smoothing, e = w * dt, k = 1f / (1f + e + 0.48f * e * e + 0.235f * e * e * e);
        float c = X - target, t = (V + w * c) * dt;
        V = (V - w * t) * k;
        X = target + (c + t) * k;
        if (Math.Abs(X - target) > epsilon || Math.Abs(V) > epsilon * 20) return true;
        X = target; V = 0;
        return false;
    }
}

class LyricsData { public string Id, Source = ""; public bool Synced, Failed; public string[] X = new string[0]; public double[] T; }

class CoverArt { public Bitmap Large, Small; public Color Accent; }

class Mini : Form
{
    // Measurements at 96 dpi and 100% size.
    const int PillWidth = 200, MaxPillWidth = 460, MinPillWidth = 40, PillHeight = 28, CardWidth = 520, CardHeight = 80, PanelHeight = 358, Gutter = 8;
    const int ListTop = 152, RowHeight = 46;

    // Theme colors. "Foreground" is the text color (dark in the light theme) and "TargetBackdrop" the settled background; Backdrop eases towards it.
    static Color Backdrop = Color.FromArgb(15, 15, 17), TargetBackdrop = Backdrop, Foreground = Color.FromArgb(245, 245, 247), Muted, Faint, FieldColor, ChipColor;
    static readonly Color Brand = Color.FromArgb(255, 70, 85);

    static string[] ThemeNames { get { return new[] { Lang.T("Dark", "Oscuro"), Lang.T("Black", "Negro"), Lang.T("Midnight", "Medianoche"), Lang.T("Wine", "Vino"), Lang.T("Light", "Claro"), Lang.T("Album art", "Car\u00e1tula") }; } }
    static readonly Color[] ThemeBackdrops = { Color.FromArgb(15, 15, 17), Color.Black, Color.FromArgb(13, 19, 36), Color.FromArgb(34, 13, 22), Color.FromArgb(246, 246, 248), Color.FromArgb(15, 15, 17) };
    const int LightTheme = 4, CoverTheme = 5;
    static readonly Color[] Accents = { Color.Empty, Brand, Color.FromArgb(255, 150, 64), Color.FromArgb(250, 205, 80), Color.FromArgb(80, 212, 140), Color.FromArgb(86, 182, 255), Color.FromArgb(172, 136, 255), Color.FromArgb(255, 124, 190) }; // the first one: follow the album art
    static int theme, fixedAccent;
    Spring fR = new Spring { X = 15 }, fG = new Spring { X = 15 }, fB = new Spring { X = 17 };
    int page, menuTheme = -1;

    const int PreviousTrack = 0, Play = 1, NextTrack = 2, MuteButton = 3, Magnifier = 4, Pin = 5;
    // Global shortcuts. Each index is its hotkey id minus 1. No letters that use AltGr (Ctrl+Alt) on a Spanish keyboard, such as Q or E.
    const int ModAlt = 1, ModCtrl = 2, ModShift = 4, CtrlAlt = ModAlt | ModCtrl;
    static string[] ShortcutNames { get { return new[] { Lang.T("Play / pause", "Pausa / reproducir"), Lang.T("Next", "Siguiente"), Lang.T("Previous", "Anterior"), Lang.T("Volume up", "Subir volumen"), Lang.T("Volume down", "Bajar volumen"), Lang.T("Hide the card", "Ocultar la tarjeta"), Lang.T("Keep it open", "Dejarla abierta"), Lang.T("Click-through", "Dejar pasar los clics"), Lang.T("Search", "Buscar"), Lang.T("Like", "Me gusta") }; } }
    static readonly int[] ShortcutOrder = { 0, 1, 2, 3, 4, 9, 8, 6, 5, 7 };
    static readonly Keys[] DefaultKeys = { Keys.P, Keys.Right, Keys.Left, Keys.Up, Keys.Down, Keys.H, Keys.F, Keys.T, Keys.B, Keys.None };
    readonly int[] shortcutMods = new int[10], shortcutKeys = new int[10];
    readonly bool[] shortcutFailed = new bool[10];
    int capturing = -1;                // shortcut waiting for its new keys
    static readonly string ShortcutsFile = BrowserHost.DataPath(BrowserHost.Folder, "shortcuts", "atajos");
    readonly Rectangle[] shortcutRows = new Rectangle[10];
    static readonly string SettingsFile = BrowserHost.DataPath(BrowserHost.Folder, "card", "tarjeta");
    // YTM_DIR allows a separate copy with its own data.
    static readonly string Title = "ytm mini" + (Environment.GetEnvironmentVariable("YTM_DIR") == null ? "" : " " + BrowserHost.Folder);

    readonly BlockingCollection<Action> jobs = new BlockingCollection<Action>();
    readonly ConcurrentDictionary<string, CoverArt> artCache = new ConcurrentDictionary<string, CoverArt>();
    readonly NotifyIcon trayIcon = new NotifyIcon();
    readonly ContextMenuStrip menu = new ContextMenuStrip(), browserMenu = new ContextMenuStrip();
    string browserName = "";
    readonly ToolStripMenuItem mPin, mTopmost, mClickThrough, mLike, mRepeat, mTimer, mTimerOff, mHide;
    Font fTitle, fBody, fPill, fSmall, fLyrics;
    readonly float dpi;
    float scale; // dpi times the chosen size
    readonly Stopwatch uptime = Stopwatch.StartNew(), sinceState = Stopwatch.StartNew();

    // Music
    volatile object state;
    volatile string notice = Lang.T("Opening...", "Abriendo...");
    volatile Item pending;     // song just picked, while YouTube loads it
    long pendingUntil;
    volatile int playingWanted = -1; // what the pause button asked for, until YouTube confirms it
    long playingUntil;
    int pausePending, seekPending;
    double seekTarget;
    volatile int volumeTarget = -1;  // requested volume the browser has not confirmed yet
    int volumePending, volumeBefore = 50;

    // Settings
    bool pinned, topmost = true, clickThrough;
    int opacity = 100, sizePercent = 100, edgeDistance = 8, position = 1; // position: column, + 3 when at the bottom
    static string[] PlaceNames { get { return new[] { Lang.T("Top left", "Arriba, izquierda"), Lang.T("Top center", "Arriba, centro"), Lang.T("Top right", "Arriba, derecha"), Lang.T("Bottom left", "Abajo, izquierda"), Lang.T("Bottom center", "Abajo, centro"), Lang.T("Bottom right", "Abajo, derecha") }; } }
    static string[] SettingNames { get { return new[] { Lang.T("Size", "Tama\u00f1o"), Lang.T("Edge distance", "Distancia al borde"), Lang.T("Opacity", "Opacidad") }; } }
    static readonly int[] Minimum = { 80, 0, 30 }, Maximum = { 160, 60, 100 }, StepSize = { 5, 2, 5 };
    bool showSettings;                       // the panel shows the settings instead of the lists
    int dragging = -1, dragValue, hoveredSetting = -1;
    long holdUntil;                  // the card moved from under the mouse: give it time to get there
    Point target;                         // window position
    Spring winX, winY;

    // Interaction
    Spring reveal, unfold, scroll;
    readonly Spring[] glow = new Spring[6];
    bool hover, draggingVolume, panel;
    volatile bool dirty = true, animating;
    long hoverStart = -1, lastMove = -10000, lastTopmost, volumeFlash = -10000, lastFrame;
    int active = -1, activeRow = -1;
    bool hoveredMore, wasPressed;
    long menuClosedAt = -10000;
    float scrollTarget;
    readonly AutoResetEvent wake = new AutoResetEvent(false);

    // Panel
    static string[] TabNames { get { return new[] { Lang.T("For you", "Para ti"), "Playlists", Lang.T("Queue", "Cola"), Lang.T("Lyrics", "Letra") }; } }
    const int ForYouTab = 0, PlaylistsTab = 1, QueueTab = 2, LyricsTab = 3;
    readonly Rectangle[] tabAreas = new Rectangle[4];
    Spring markX, markW;              // background of the active tab, which slides
    int activeTab, hoveredTab = -1;
    bool picking, creating;            // picking a playlist for a song; typing the name of a new one
    Item toAdd;
    Item openedList;                  // playlist currently open
    volatile List<Item> rows, recommended, myLists;
    volatile string viewKind = "songs"; // songs | playlists | queue | lyrics | pick a playlist
    volatile string emptyMessage = Lang.T("No results", "Sin resultados");
    volatile int version;               // changes with each view: discards late responses
    int pickedIndex = -1;
    // Reordering the queue: the row pressed, whether it is being dragged, and where it would land.
    int pressedRow = -1, dropRow, pressedY, dragY, queueEdits;
    float pressedScroll, dragScroll; // where the list was, and how much it has scrolled since
    bool movingRow;
    List<Item> pressedList;
    float[] rowShift = new float[0]; // how far the other rows have moved to make room
    volatile bool loading;
    string text = "", panelNotice;
    long panelNoticeUntil, searchAt = -1;
    bool typing;
    IntPtr previousWindow;

    Rectangle[] buttons;
    readonly Rectangle[] settingBars = new Rectangle[3], modeAreas = new Rectangle[3];
    Rectangle lyricsSwitch, startupSwitch, restSwitch;
    readonly Rectangle[] languageAreas = new Rectangle[3];
    readonly List<Tuple<ToolStripMenuItem, string, string>> menuTexts = new List<Tuple<ToolStripMenuItem, string, string>>(); // item, English, Spanish

    // Rest: after a while paused the browser is closed, and it comes back with the same song and queue.
    const int RestAfter = 10 * 60000;
    volatile object resting;             // what to load when it wakes up, or null
    bool restWhenPaused = true;
    long lastPlaying;

    // Account
    volatile int session = -1;           // -1 not known yet, 0 signed out, 1 signed in
    volatile object account;             // name, handle and picture
    volatile string accountBusy;         // what is being done with the account, or null
    volatile bool accountFailed;
    bool confirmSignOut;

    // Lyrics
    volatile LyricsData lyrics;
    volatile string requestedLyrics;
    LyricsData measuredLyrics;
    float lyricsScale;
    float[] lyricsY;                     // where each line starts; the last one is the total height
    Spring liveLine;                        // highlighted line: moves from one to the next smoothly
    long manualUntil = -10000;          // after using the wheel, stop following the song for a moment
    bool lyricsInPill;
    string pillLine; float lineWidth, lineScale; long lineChangedAt = -10000;
    Spring pillWidthSpring = new Spring { X = PillWidth };
    float targetWidth = PillWidth;
    readonly Graphics measurer = Graphics.FromHwnd(IntPtr.Zero);

    // Game mode: 0 off, 1 subtle, 2 hidden
    static string[] ModeNames { get { return new[] { Lang.T("Off", "No"), Lang.T("Subtle", "Discreta"), Lang.T("Hidden", "Oculta") }; } }
    int gameMode = 1;
    bool inGame, pinnedInGame, ghost;
    long gameCheckedAt, songChangedAt = -10000;
    string idSeen = "";
    Spring presence = new Spring { X = 1 };

    // Sleep timer
    long stopAt = -1, endSince;
    bool stopAtEnd, startsWithWindows;
    string endId = "", timerText = "";
    double endLeft = 999;
    volatile int fadeState;               // 0 no, 1 fading out, 2 the user changed it, 3 cancelled
    Rectangle volumeBar, timeBar, field, gearArea, resetArea, miniScreen;
    readonly Rectangle[] pageTabs = new Rectangle[4], accountButtons = new Rectangle[2], themeTiles = new Rectangle[6], accentChips = new Rectangle[8];

    static readonly string Folder = Path.GetDirectoryName(typeof(Mini).Assembly.Location), Terminal = Path.Combine(Folder, "ytm.exe");

    public static void Launch()
    {
        Process.Start(new ProcessStartInfo(Terminal, "mini-window") { UseShellExecute = false, CreateNoWindow = true });
    }

    // When Windows starts it does not open the browser: it waits until you press play or search.
    public static void RunCard(bool atStartup = false)
    {
        // If a card is already open (maybe from an older version), this one replaces it.
        var oldArt = FindWindow(null, Title);
        if (oldArt != IntPtr.Zero) PostMessage(oldArt, 0x10, IntPtr.Zero, IntPtr.Zero);
        using (var m = new Mutex(false, Title.Replace("\\", "/").Replace(" ", "-")))
        {
            try { if (!m.WaitOne(4000)) return; } catch (AbandonedMutexException) { }
            SetProcessDPIAware();
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            ServicePointManager.DefaultConnectionLimit = 6;
            Application.EnableVisualStyles();
            Application.Run(new Mini(atStartup));
        }
    }

    Mini(bool atStartup)
    {
        using (var g = Graphics.FromHwnd(IntPtr.Zero)) dpi = scale = g.DpiX / 96f;
        Text = Title;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;


        menu.Renderer = new FlatRenderer(); menu.Font = MakeFont("Segoe UI", 12.5f);
        mLike = AddOption("Like", "Me gusta", Icons.Heart, ToggleLike);
        var mShuffle = AddOption("Shuffle the queue", "Mezclar la cola", Icons.Shuffle, () => SendCommand("shuffle"));
        mRepeat = AddOption("Repeat", "Repetir", Icons.Repeat, () => SendCommand("toggleRepeat"));
        AddOption("Start song radio", "Radio de esta canci\u00f3n", Icons.Radio, Radio);
        AddOption("Add to playlist", "Agregar a playlist", Icons.Plus, OpenTargets);
        AddOption("Open the console", "Abrir la consola", Icons.Terminal, () => Process.Start(new ProcessStartInfo(Terminal) { UseShellExecute = true }));
        menu.Items.Add(new ToolStripSeparator());
        mPin = AddOption("Keep open", "Dejar abierta", null, TogglePin);
        mTopmost = AddOption("Always on top", "Siempre encima", null, () => { topmost = !topmost; mTopmost.Checked = topmost; SetTopmost(topmost); SaveSettings(); });
        mClickThrough = AddOption("Click-through", "Dejar pasar los clics", null, ToggleClickThrough);
        mTimer = AddOption("Sleep timer", "Temporizador", Icons.Moon, () => { });
        foreach (var v in new[] { 15, 30, 60, 90 }) { var n = v; AddTimerOption(n + " minutes", n + " minutos", () => SetTimer(n)); }
        AddTimerOption("When this song ends", "Al acabar la canci\u00f3n", () => SetTimer(0));
        mTimerOff = AddTimerOption("Turn off", "Desactivar", () => SetTimer(-1));
        AddOption("Settings", "Ajustes", Icons.Gear, OpenSettings);
        menu.Items.Add(new ToolStripSeparator());
        mHide = AddOption("Hide", "Ocultar", null, ToggleVisible);
        AddOption("Close the card", "Cerrar la tarjeta", Icons.Cross, Close);
        AddOption("Stop the music", "Parar la musica", Icons.Stop, () => { try { BrowserHost.CloseBrowser(); } catch { } Close(); });
        RoundCorners(menu); RoundCorners(mTimer.DropDown); RoundCorners(browserMenu);
        browserMenu.Renderer = menu.Renderer; browserMenu.Font = menu.Font;
        // These options keep the menu open, so you can press several in a row.
        ToolStripItem picked = null;
        menu.ItemClicked += (s, e) => picked = e.ClickedItem;
        mTimer.DropDown.ItemClicked += (s, e) => picked = e.ClickedItem;
        menu.Closing += (s, e) =>
        {
            if (e.CloseReason != ToolStripDropDownCloseReason.ItemClicked) return;
            e.Cancel = picked == mLike || picked == mShuffle || picked == mRepeat || picked == mPin || picked == mTopmost;
        };
        menu.Closed += (s, e) => { if (e.CloseReason != ToolStripDropDownCloseReason.ItemClicked) menuClosedAt = uptime.ElapsedMilliseconds; };

        trayIcon.Icon = AppIcon(); trayIcon.Text = "ytm mini"; trayIcon.ContextMenuStrip = menu; trayIcon.Visible = true;
        trayIcon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ToggleVisible(); };
        LoadSettings(); LoadShortcuts();
        CheckTheme(); Backdrop = TargetBackdrop; fR.X = TargetBackdrop.R; fG.X = TargetBackdrop.G; fB.X = TargetBackdrop.B; DeriveColors();
        UpdateLayout();
        PlaceWindow();
        Location = target;

        new Thread(WorkerLoop) { IsBackground = true }.Start();
        new Thread(PollLoop) { IsBackground = true }.Start();
        if (atStartup) { notice = Lang.T("Music is closed", "Musica cerrada"); Music.OnlyIfOpen = true; }
        else jobs.Add(() => { WithMusic(() => { state = Music.Call("state"); }); sinceState.Restart(); notice = null; });
    }

    ToolStripMenuItem AddTimerOption(string en, string es, Action a)
    {
        var m = new ToolStripMenuItem(Lang.T(en, es), null, (s, e) => a()) { ForeColor = Foreground, Padding = new Padding(0, E(3), 0, E(3)) };
        menuTexts.Add(Tuple.Create(m, en, es));
        mTimer.DropDownItems.Add(m);
        return m;
    }

    // ---------- Sleep timer ----------

    // 0: when the song ends. -1: turn off.
    void SetTimer(int minutes)
    {
        if (fadeState == 1) fadeState = 3;
        stopAt = minutes > 0 ? uptime.ElapsedMilliseconds + minutes * 60000L : -1;
        stopAtEnd = minutes == 0; endId = ""; endLeft = 999;
        Redraw();
    }

    string TimerLabel(long t)
    {
        if (stopAtEnd) return Lang.T("at song end", "al final");
        if (stopAt < 0) return "";
        long s = Math.Max(0, (stopAt - t + 999) / 1000);
        return s > 60 ? (s + 59) / 60 + " min" : s + " s";
    }

    void CheckTimer(long t)
    {
        if (stopAt >= 0 && t >= stopAt) { stopAt = -1; StopMusic(true); }
        if (stopAtEnd && state != null && pending == null && !Json.Bool(state, "ad"))
        {
            string id = Json.Str(state, "id"); double d = Json.Num(state, "d");
            if (id != endId)
            {
                bool ended = endId != "" && endLeft < 2;
                endId = id; endSince = t; endLeft = 999;
                if (ended) { stopAtEnd = false; StopMusic(false); } // if you changed the song yourself, wait for the new one
            }
            else if (d > 0 && t - endSince > 1500)
            {
                endLeft = d - CurrentTime();
                if (endLeft < 0.6 && IsPlaying()) { stopAtEnd = false; StopMusic(false); }
            }
        }
        var x = TimerLabel(t);
        if (x != timerText) { timerText = x; dirty = true; }
    }

    // Fades out, pauses, and restores the volume for next time.
    void StopMusic(bool gentle)
    {
        new Thread(() =>
        {
            try
            {
                var e = Music.Call("state");
                if (!Json.Bool(e, "playing")) return;
                int v = (int)Json.Num(e, "vol");
                fadeState = 1;
                for (int i = 19; gentle && i >= 0 && fadeState == 1; i--) { Music.Call("volume", v * i / 20); Thread.Sleep(400); }
                if (fadeState == 1) { Music.Call("stop"); Thread.Sleep(300); }
                if (fadeState != 2) Music.Call("volume", v);
            }
            catch (Exception) { } // the music was already closed
            finally { fadeState = 0; Redraw(); }
        }).Start();
    }

    // ---------- Start with Windows ----------

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    static bool StartsWithWindows()
    {
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) if (k == null || k.GetValue(Title) == null) return false;
            using (var k = Registry.CurrentUser.OpenSubKey(ApprovedKey)) // Task Manager may have it disabled
            {
                var b = k == null ? null : k.GetValue(Title) as byte[];
                return b == null || b.Length == 0 || (b[0] & 1) == 0;
            }
        }
        catch { return false; }
    }

    void SetStartsWithWindows(bool enable)
    {
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (enable) k.SetValue(Title, "\"" + Path.Combine(Folder, "ytmw.exe") + "\" mini-inicio"); else k.DeleteValue(Title, false);
            using (var k = Registry.CurrentUser.OpenSubKey(ApprovedKey, true)) if (k != null) k.DeleteValue(Title, false);
        }
        catch { } // read again: the switch shows what was really saved
        startsWithWindows = StartsWithWindows(); Redraw();
    }

    int E(double v) { return (int)Math.Round(v * scale); }
    Rectangle R(double x, double y, double w, double h) { return new Rectangle(E(x), E(y), E(w), E(h)); }
    Font MakeFont(string f, float px) { return new Font(f, (float)Math.Round(px * scale), GraphicsUnit.Pixel); } // whole size: sharp text
    void Redraw() { dirty = true; wake.Set(); }

    // The chosen size, limited to what fits on the screen.
    float ComputeScale()
    {
        var a = Screen.PrimaryScreen.WorkingArea;
        return Math.Min(dpi * sizePercent / 100f, Math.Min(a.Height / (float)(CardHeight + PanelHeight + Gutter + 14), a.Width / (float)(CardWidth + 24)));
    }

    // Everything that depends on the size. Runs again when it changes.
    void UpdateLayout()
    {
        float before = scale; scale = ComputeScale();
        foreach (var f in new[] { fTitle, fBody, fPill, fSmall, fLyrics }) if (f != null) f.Dispose();
        fTitle = MakeFont("Segoe UI Semibold", 14); fBody = MakeFont("Segoe UI", 12); fPill = MakeFont("Segoe UI Semibold", 12); fSmall = MakeFont("Segoe UI Semibold", 12); fLyrics = MakeFont("Segoe UI Semibold", 16);

        buttons = new[] { R(244, 21, 28, 28), R(276, 17, 36, 36), R(316, 21, 28, 28), R(360, 22, 26, 26), R(460, 22, 26, 26), R(487, 22, 26, 26) };
        volumeBar = R(390, 23, 62, 24); timeBar = R(14, 64, 492, 14); field = R(12, 84, 496, 34);
        int px = E(12); var widths = new[] { 64, 74, 52, 56 };
        for (int i = 0; i < tabAreas.Length; i++) { tabAreas[i] = new Rectangle(px, E(123), E(widths[i]), E(24)); px += E(widths[i] + 4); }
        markX.X = tabAreas[activeTab].X; markW.X = tabAreas[activeTab].Width;
        for (int i = 0; i < 4; i++) pageTabs[i] = R(106 + i * 76, 88, 74, 24);
        for (int i = 0; i < 2; i++) accountButtons[i] = R(16 + i * 158, 194, 150, 32);
        for (int i = 0; i < 10; i++) shortcutRows[i] = R(8, 117 + i * 29, 504, 28);
        for (int i = 0; i < 6; i++) themeTiles[i] = R(16 + i % 3 * 166, 146 + i / 3 * 80, 158, 72);
        for (int i = 0; i < 8; i++) accentChips[i] = R(18 + i * 42, 348, 28, 28);
        gearArea = R(484, 123, 24, 24); resetArea = R(416, 86, 92, 26); miniScreen = R(156, 218, 178, 72); lyricsSwitch = R(156, 364, 40, 22); startupSwitch = R(156, 396, 40, 22); restSwitch = R(464, 396, 40, 22);
        for (int i = 0; i < 3; i++) { modeAreas[i] = R(156 + i * 84, 299, 80, 26); languageAreas[i] = R(156 + i * 84, 331, 80, 26); }
        for (int i = 0; i < 3; i++) settingBars[i] = R(156, 116 + i * 33, 266, 26);

        scrollTarget *= scale / before; scroll.X = scrollTarget; scroll.V = 0;
        artCache.Clear(); // album art is cached at the exact size
        FreeCanvas();
        Size = new Size(E(CardWidth + 24), E(CardHeight + PanelHeight + Gutter + 14));
        dirty = true;
    }

    ToolStripMenuItem AddOption(string en, string es, Icons.IconPainter icon, Action a)
    {
        var m = new ToolStripMenuItem(Lang.T(en, es), icon == null ? null : Icons.ToImage(icon, Foreground), (s, e) => a()) { ForeColor = Foreground, Padding = new Padding(0, E(3), 0, E(3)) };
        m.Tag = icon;
        menuTexts.Add(Tuple.Create(m, en, es));
        menu.Items.Add(m);
        return m;
    }

    static void RoundCorners(ToolStripDropDown d) { d.HandleCreated += (s, e) => { int v = 2; DwmSetWindowAttribute(d.Handle, 33, ref v, 4); }; }

    // ---------- Window ----------

    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        get { var c = base.CreateParams; c.ExStyle |= 0x08000000 | 0x80 | 0x80000 | (clickThrough || ghost ? 0x20 : 0); return c; } // NOACTIVATE | TOOLWINDOW | LAYERED | TRANSPARENT
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int failures = RegisterShortcuts();
        if (failures > 0) trayIcon.BalloonTipText = failures + Lang.T(" shortcut(s) are taken by another program. You can change them in Settings.", " atajo(s) ya los usa otro programa. Puedes cambiarlos en Ajustes.");
        SetTopmost(topmost);
        dirty = true;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (!string.IsNullOrEmpty(trayIcon.BalloonTipText)) trayIcon.ShowBalloonTip(4000);
        new Thread(FrameLoop) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0021) { m.Result = new IntPtr(3); return; } // MOUSEACTIVATE: handle the click without activating
        if (m.Msg == WakeMessage) // from "ytm pause" and the like
        {
            if (resting == null) return;
            int w = m.WParam.ToInt32();
            if (w == 0) TogglePause(); else SkipTrack(w == 1 ? "next" : "previous");
            m.Result = new IntPtr(1);
            return;
        }
        if (m.Msg == 0x0312)
            switch (m.WParam.ToInt32())
            {
                case 1: TogglePause(); break;
                case 2: SkipTrack("next"); break;
                case 3: SkipTrack("previous"); break;
                case 4: Volume(5); break;
                case 5: Volume(-5); break;
                case 6: ToggleVisible(); break;
                case 7: TogglePin(); break;
                case 8: ToggleClickThrough(); break;
                case 10: ToggleLike(); break;
                case 9: if (typing) { StopTyping(); OpenPanel(false); } else { if (!Visible) ToggleVisible(); OpenPanel(true); StartTyping(); } break;
            }
        base.WndProc(ref m);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        SaveSettings();
        ReleaseShortcuts();
        trayIcon.Visible = false;
        base.OnFormClosed(e);
    }

    void SetTopmost(bool enable) { SetWindowPos(Handle, new IntPtr(enable ? -1 : -2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); }
    bool Pinned { get { return inGame ? pinnedInGame : pinned; } }
    void TogglePin() { if (inGame) pinnedInGame = !pinnedInGame; else pinned = !pinned; mPin.Checked = Pinned; SaveSettings(); Redraw(); }

    // A fullscreen game (or video) is in front. While typing in the card, the previous answer is kept.
    void CheckGame()
    {
        var w = GetForegroundWindow();
        bool j = gameMode > 0 && (w == Handle || w == IntPtr.Zero ? inGame : IsFullscreen(w));
        if (j == inGame) return;
        inGame = j; pinnedInGame = false; mPin.Checked = Pinned; dirty = true;
    }

    internal static bool IsFullscreen(IntPtr w)
    {
        int q; if (SHQueryUserNotificationState(out q) == 0 && q == 3) return true; // game in exclusive fullscreen
        var c = new System.Text.StringBuilder(128); GetClassName(w, c, 128);
        if (Array.IndexOf(new[] { "Progman", "WorkerW", "Shell_TrayWnd", "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "MultitaskingViewFrame", "ForegroundStaging" }, c.ToString()) >= 0) return false; // desktop, Start, Alt+Tab
        if ((GetWindowLong(w, -16) & 0xC00000) == 0xC00000 || IsZoomed(w)) return false; // regular maximized window
        var r = new int[4]; var s = Screen.PrimaryScreen.Bounds;
        return GetWindowRect(w, r) && r[0] <= s.Left && r[1] <= s.Top && r[2] >= s.Right && r[3] >= s.Bottom;
    }
    void ToggleVisible() { Visible = !Visible; if (Visible) { SetTopmost(topmost); Redraw(); } }
    void ToggleClickThrough() { clickThrough = !clickThrough; mClickThrough.Checked = clickThrough; UpdateStyles(); SetTopmost(topmost); Redraw(); }

    bool AtBottom { get { return position >= 3; } }

    // Recalculated every second because some games change the resolution.
    void PlaceWindow(bool scrolling = false)
    {
        if (Math.Abs(ComputeScale() - scale) > 0.001f) UpdateLayout();
        var s = Screen.PrimaryScreen; var a = s.WorkingArea; int d = (int)Math.Round(edgeDistance * dpi), col = position % 3;
        var p = new Point(
            col == 0 ? a.X + d - X0 : col == 1 ? s.Bounds.X + (s.Bounds.Width - Width) / 2 : a.Right - d - X0 - E(CardWidth),
            AtBottom ? a.Bottom - d - Height + E(Gutter) : a.Y + d - E(Gutter));
        if (target == p) return;
        target = p; dirty = true;
        if (!scrolling) { winX.X = p.X; winY.X = p.Y; winX.V = winY.V = 0; }
    }

    // Moves the island elsewhere, sliding from where it is now.
    void MoveIsland(int place)
    {
        var i = IslandBounds(); float x = winX.X + i.X, y = winY.X + i.Y;
        position = place;
        i = IslandBounds(); winX.X = x - i.X; winY.X = y - i.Y; winX.V = winY.V = 0;
        PlaceWindow(true);
        HoldOpen(); SaveSettings();
    }

    void HoldOpen() { hover = true; holdUntil = uptime.ElapsedMilliseconds + 5000; Redraw(); }

    void LoadSettings()
    {
        try
        {
            var p = File.ReadAllText(SettingsFile).Split(',');
            pinned = p[0] == "1"; topmost = p[1] == "1";
            opacity = Clamp(2, int.Parse(p[2]));
            sizePercent = Clamp(0, int.Parse(p[3])); position = Math.Max(0, Math.Min(5, int.Parse(p[4]))); edgeDistance = Clamp(1, int.Parse(p[5]));
            lyricsInPill = p[6] == "1"; gameMode = Math.Max(0, Math.Min(2, int.Parse(p[7])));
            theme = Math.Max(0, Math.Min(5, int.Parse(p[8]))); fixedAccent = Math.Max(0, Math.Min(7, int.Parse(p[9])));
            restWhenPaused = p.Length < 11 || p[10] == "1";
        }
        catch { } // first run, or a file from an older version
        mPin.Checked = pinned; mTopmost.Checked = topmost;
    }

    void SaveSettings() { try { File.WriteAllText(SettingsFile, (pinned ? 1 : 0) + "," + (topmost ? 1 : 0) + "," + opacity + "," + sizePercent + "," + position + "," + edgeDistance + "," + (lyricsInPill ? 1 : 0) + "," + gameMode + "," + theme + "," + fixedAccent + "," + (restWhenPaused ? 1 : 0)); } catch { } }

    // ---------- Frame pacing ----------

    // Frame pacing. While animating it follows the display refresh; when idle it does almost nothing.
    void FrameLoop()
    {
        while (true)
        {
            if (animating)
            {
                long a = uptime.ElapsedMilliseconds;
                if (DwmFlush() != 0 || uptime.ElapsedMilliseconds - a < 1) Thread.Sleep(4);
            }
            else wake.WaitOne(90);
            try { Invoke((Action)Tick); } catch { if (IsDisposed || Disposing) return; }
        }
    }

    void Tick()
    {
        CheckTimer(uptime.ElapsedMilliseconds); // also while the card is hidden
        if (!Visible) { animating = false; return; }
        long t = uptime.ElapsedMilliseconds;
        float dt = Math.Min(0.034f, Math.Max(0.001f, (t - lastFrame) / 1000f));
        lastFrame = t;
        if (t - lastTopmost > 1000) { lastTopmost = t; PlaceWindow(); if (topmost && !browserMenu.Visible) SetTopmost(true); } // some games put themselves in front

        if (t - gameCheckedAt > 500) { gameCheckedAt = t; CheckGame(); }
        string idNow = Json.Str(state, "id");
        if (idNow != "" && idNow != idSeen) { idSeen = idNow; songChangedAt = t; }

        bool inside = !clickThrough && !ghost && IslandBounds().Contains(PointToClient(Cursor.Position));
        bool recent = t - lastMove < 350;
        if (!hover && hoverStart >= 0)
        {
            if (!inside && !recent) hoverStart = -1;
            else if (t - hoverStart > (inGame ? 400 : 90)) hover = true; // avoids opening when the mouse is just passing by
        }
        if (inside && winX.X == target.X && winY.X == target.Y) holdUntil = 0; // the mouse got there
        bool hold = menu.Visible || browserMenu.Visible || draggingVolume || typing || dragging >= 0 || pressedRow >= 0 || t < holdUntil;
        if (hover && !inside && !recent && !hold) { hover = false; hoverStart = -1; }
        if (!inside && !recent && (active >= 0 || activeRow >= 0)) { active = -1; if (!typing) activeRow = -1; dirty = true; }

        // The menu does not take focus, so it must be closed by hand on an outside click.
        // Only a new press counts: the one that opens the menu stays down for a moment.
        bool pressed = MouseButtons != MouseButtons.None;
        if (menu.Visible)
        {
            if (pressed && !wasPressed && !InMenu(Cursor.Position)) menu.Close();
            else UpdateMenuTexts();
        }
        if (browserMenu.Visible && pressed && !wasPressed && !browserMenu.Bounds.Contains(Cursor.Position)) browserMenu.Close();
        wasPressed = pressed;
        if (panelNotice != null && t > panelNoticeUntil) { panelNotice = null; dirty = true; }
        if (searchAt >= 0 && t >= searchAt) { searchAt = -1; SearchFor(); }
        if (pending != null && (t > pendingUntil || Json.Str(state, "id") == pending.Id)) { pending = null; dirty = true; }

        bool isOpened = Pinned || hover || hold;
        if (!isOpened) panel = false;
        bool moving = reveal.Advance(isOpened ? 1 : 0, dt, 0.085f, 0.001f);
        moving |= unfold.Advance(panel ? 1 : 0, dt, 0.095f, 0.001f);
        moving |= winX.Advance(target.X, dt, 0.09f, 0.4f) | winY.Advance(target.Y, dt, 0.09f, 0.4f);
        // Less intrusive in a game: it only shows when the song or the volume changes.
        bool peeks = panelNotice != null || t - songChangedAt < 4500 || t - volumeFlash < 1600;
        CheckLine(t);
        targetWidth = pillLine != null ? Math.Max(120, Math.Min(MaxPillWidth, lineWidth / scale + 50)) : inGame && !peeks ? MinPillWidth : PillWidth;
        if (t - volumeFlash < 1600) targetWidth = PillWidth;
        float visibility = !inGame || isOpened ? 1 : gameMode == 2 ? (peeks ? 0.9f : 0) : peeks || pillLine != null ? 0.9f : 0.55f;
        moving |= pillWidthSpring.Advance(targetWidth, dt, 0.09f, 0.1f);
        moving |= EaseTheme(dt);
        moving |= presence.Advance(visibility, dt, 0.12f, 0.004f);
        if (ghost != (visibility == 0)) { ghost = visibility == 0; UpdateStyles(); SetTopmost(topmost); } // hidden: clicks go to the game
        if (panel && !showSettings && viewKind == "lyrics") moving |= FollowLyrics(t, dt);
        if (pressedRow >= 0) moving |= FollowDrag(dt);
        moving |= scroll.Advance(scrollTarget, dt, 0.06f, 0.3f);
        moving |= markX.Advance(tabAreas[activeTab].X, dt, 0.07f, 0.3f);
        moving |= markW.Advance(tabAreas[activeTab].Width, dt, 0.07f, 0.3f);
        for (int i = 0; i < glow.Length; i++) moving |= glow[i].Advance(i == active ? 1 : 0, dt, 0.05f, 0.01f);

        if (moving || dirty || presence.X > 0 && IsPlaying() || loading || typing || t - volumeFlash < 1600) { dirty = false; PaintCanvas(); }
        animating = moving || menu.Visible || browserMenu.Visible || t - lineChangedAt < 200 || (hoverStart >= 0 && !hover);
    }

    void UpdateMenuTexts()
    {
        string g = Json.Bool(state, "liked") ? Lang.T("Remove like", "Quitar me gusta") : Lang.T("Like", "Me gusta"), r = Json.Str(state, "repeat");
        r = r == "ALL" ? Lang.T("Repeat: all", "Repetir: todo") : r == "ONE" ? Lang.T("Repeat: one", "Repetir: una") : Lang.T("Repeat: off", "Repetir: no");
        if (mLike.Text != g) mLike.Text = g;
        if (mRepeat.Text != r) mRepeat.Text = r;
        string m = timerText == "" ? Lang.T("Sleep timer", "Temporizador") : Lang.T("Sleep timer: ", "Temporizador: ") + timerText;
        if (mTimer.Text != m) mTimer.Text = m;
        mTimerOff.Visible = timerText != "";
    }

    bool InMenu(Point p)
    {
        return menu.Bounds.Contains(p) || mTimer.DropDown.Visible && mTimer.DropDown.Bounds.Contains(p);
    }

    RectangleF IslandBounds()
    {
        float a = reveal.X, w = (pillWidthSpring.X + (CardWidth - pillWidthSpring.X) * a) * scale, h = (PillHeight + (CardHeight - PillHeight) * a + PanelHeight * unfold.X * a) * scale;
        int col = position % 3, total = E(CardWidth);
        return new RectangleF(col == 0 ? X0 : col == 1 ? (Width - w) / 2 : X0 + total - w, AtBottom ? Height - E(Gutter) - h : E(Gutter), w, h);
    }

    // Card corner. When at the bottom, the panel opens upwards and the controls stay put.
    int X0 { get { return (Width - E(CardWidth)) / 2; } }
    int Y0 { get { return AtBottom ? Height - E(Gutter) - E(CardHeight) : E(Gutter); } }
    int PanelLift { get { return AtBottom ? E(CardHeight + PanelHeight - 6) : 0; } }

    // ---------- Mouse ----------

    Point Local(Point p)
    {
        p = new Point(p.X - X0, p.Y - Y0);
        if (AtBottom && p.Y < 0) p.Y = Math.Max(E(CardHeight), p.Y + PanelLift); // it is in the panel
        else if (AtBottom) p.Y = Math.Min(p.Y, E(CardHeight) - 1);
        return p;
    }
    int ButtonAt(Point p) { for (int i = 0; i < buttons.Length; i++) if (buttons[i].Contains(p)) return i; return -1; }
    Rectangle ListArea { get { return R(8, ListTop, CardWidth - 16, CardHeight + PanelHeight - ListTop - 8); } }

    int RowAt(Point p)
    {
        var l = rows; var a = ListArea;
        if (showSettings || !a.Contains(p)) return -1;
        if (viewKind == "lyrics") return LineAt(p.Y - a.Y + scroll.X);
        if (l == null) return -1;
        int i = (int)((p.Y - a.Y + scroll.X) / E(RowHeight));
        return i >= 0 && i < l.Count ? i : -1;
    }
    bool OnMore(Point p) { return viewKind != "lyrics" && viewKind != "pick" && p.X > ListArea.Right - E(42); }
    bool OnHeader(Point p) { return p.Y >= tabAreas[0].Y && p.Y < tabAreas[0].Bottom; }
    int TabAt(Point p) { for (int i = 0; i < tabAreas.Length; i++) if (tabAreas[i].Contains(p)) return i; return -1; }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        var p = Local(e.Location);
        if (pressedRow >= 0) return;
        if (e.Button == MouseButtons.Right) { OpenMenu(); return; }
        if (e.Button != MouseButtons.Left) return;
        if (reveal.X < 0.6f) { hover = true; lastMove = uptime.ElapsedMilliseconds; if (hoverStart < 0) hoverStart = lastMove; Redraw(); return; }

        if (panel && p.Y >= E(CardHeight))
        {
            if (showSettings) { ClickSetting(p); return; }
            if (gearArea.Contains(p)) { OpenSettings(); return; }
            if (field.Contains(p))
            {
                if (text != "" && p.X > field.Right - E(34)) SetQuery("");
                StartTyping();
                return;
            }
            if (OnHeader(p))
            {
                if (picking) { BackFromTargets(); return; }
                if (text != "") return;
                if (openedList != null) { openedList = null; ShowTab(); return; }
                int z = TabAt(p);
                if (z >= 0) { activeTab = z; ShowTab(); }
                return;
            }
            if (OffersSignIn && ListArea.Contains(p)) { OpenSettings(); OpenAccount(); return; }
            int f = RowAt(p);
            if (f >= 0)
            {
                if (OnMore(p)) QuickAction(f);
                else if (viewKind == "queue") { pressedRow = dropRow = f; pressedY = dragY = p.Y; pressedList = rows; movingRow = false; pressedScroll = scroll.X; dragScroll = 0; } // a click or a drag: known on release
                else PickItem(f);
            }
            return;
        }
        if (volumeBar.Contains(p)) { draggingVolume = true; VolumeAt(p.X); return; }
        if (timeBar.Contains(p)) { SeekTo(p.X); return; }
        switch (ButtonAt(p))
        {
            case PreviousTrack: SkipTrack("previous"); return;
            case Play: TogglePause(); return;
            case NextTrack: SkipTrack("next"); return;
            case MuteButton: ToggleMute(); return;
            case Magnifier: OpenPanel(!panel || showSettings); return;
            case Pin: TogglePin(); return;
        }
        OpenMenu();
    }

    void OpenMenu()
    {
        if (menu.Visible || uptime.ElapsedMilliseconds - menuClosedAt < 250) { menu.Close(); return; } // a second click closes it
        wasPressed = true;
        UpdateMenuTexts();
        var i = IslandBounds(); var m = menu.GetPreferredSize(Size.Empty);
        float y = AtBottom ? Math.Max(i.Y, Y0) - E(6) - m.Height : Math.Min(i.Bottom, Y0 + E(CardHeight)) + E(6);
        menu.Show(PointToScreen(new Point((int)(i.X + (i.Width - m.Width) / 2), (int)y)));
    }

    // ---------- Shortcuts ----------

    void DefaultShortcuts() { for (int i = 0; i < 10; i++) { shortcutKeys[i] = (int)DefaultKeys[i]; shortcutMods[i] = shortcutKeys[i] == 0 ? 0 : CtrlAlt; } }

    void LoadShortcuts()
    {
        DefaultShortcuts();
        try
        {
            var l = File.ReadAllText(ShortcutsFile).Split(',');
            for (int i = 0; i < 10 && i < l.Length; i++)
            {
                var p = l[i].Split(':'); int m = int.Parse(p[0]), k = int.Parse(p[1]);
                if (k >= 0 && k < 255 && m >= 0 && m < 8) { shortcutMods[i] = k == 0 ? 0 : m; shortcutKeys[i] = k; }
            }
        }
        catch { } // none has been changed yet
        UpdateMenuKeys();
    }

    void SaveShortcuts()
    {
        var l = new string[10]; for (int i = 0; i < 10; i++) l[i] = shortcutMods[i] + ":" + shortcutKeys[i];
        try { File.WriteAllText(ShortcutsFile, string.Join(",", l)); } catch { }
        UpdateMenuKeys();
    }

    void UpdateMenuKeys()
    {
        mLike.ShortcutKeyDisplayString = KeysText(9, ""); mPin.ShortcutKeyDisplayString = KeysText(6, "");
        mClickThrough.ShortcutKeyDisplayString = KeysText(7, ""); mHide.ShortcutKeyDisplayString = KeysText(5, "");
    }
    string KeysText(int i, string emptyText) { return shortcutKeys[i] == 0 ? emptyText : KeysText(shortcutMods[i], (Keys)shortcutKeys[i]); }

    int RegisterShortcuts()
    {
        int n = 0;
        for (int i = 0; i < 10; i++)
        {
            UnregisterHotKey(Handle, i + 1);
            shortcutFailed[i] = shortcutKeys[i] != 0 && !RegisterHotKey(Handle, i + 1, shortcutMods[i], shortcutKeys[i]);
            if (shortcutFailed[i]) n++;
        }
        return n;
    }

    // While new keys are being picked, the current shortcuts must not fire.
    void ReleaseShortcuts() { for (int i = 1; i <= 10; i++) UnregisterHotKey(Handle, i); }
    void EndCapture() { if (capturing < 0) return; capturing = -1; RegisterShortcuts(); }

    void CaptureKeys(Keys k)
    {
        var pressedKey = k & Keys.KeyCode; int i = capturing;
        if (pressedKey == Keys.ControlKey || pressedKey == Keys.ShiftKey || pressedKey == Keys.Menu || pressedKey == Keys.LWin || pressedKey == Keys.RWin) { Redraw(); return; } // more keys to come
        int m = ((k & Keys.Control) != 0 ? ModCtrl : 0) | ((k & Keys.Alt) != 0 ? ModAlt : 0) | ((k & Keys.Shift) != 0 ? ModShift : 0);
        if (m == 0 && pressedKey == Keys.Escape) { StopTyping(); return; }
        if (m == 0 && (pressedKey == Keys.Delete || pressedKey == Keys.Back)) { Assign(i, 0, 0); NotifyPanel(Lang.T("No shortcut: ", "Sin atajo: ") + ShortcutNames[i]); return; }
        var x = ProblemWith(i, m, (int)pressedKey);
        if (x == null)
        {
            // Checked with Windows before accepting it.
            if (RegisterHotKey(Handle, 99, m, (int)pressedKey)) UnregisterHotKey(Handle, 99);
            else x = KeysText(m, pressedKey) + Lang.T(" is taken by another program", " lo usa otro programa");
        }
        if (x != null) { NotifyPanel(x); return; } // keeps waiting for another combination
        Assign(i, m, (int)pressedKey);
        NotifyPanel(Lang.T("Done: ", "Listo: ") + KeysText(m, pressedKey));
    }

    void Assign(int i, int m, int k) { shortcutMods[i] = m; shortcutKeys[i] = k; SaveShortcuts(); StopTyping(); }

    // Why that combination is a bad idea, or null if it is fine.
    string ProblemWith(int i, int m, int k)
    {
        var t = (Keys)k; bool isFunctionKey = t >= Keys.F1 && t <= Keys.F24;
        int howMany = (m & 1) + (m >> 1 & 1) + (m >> 2 & 1);
        if (t == Keys.F4 && (m & ModAlt) != 0 || t == Keys.F12 && m == 0 || t == Keys.Escape || t == Keys.Tab) return Lang.T("Windows uses that one", "Esa la usa Windows");
        if (!isFunctionKey && howMany < 2) return Lang.T("Use two: Ctrl+Alt, Ctrl+Shift or Alt+Shift", "Usa dos: Ctrl+Alt, Ctrl+Shift o Alt+Shift"); // otherwise it would block Ctrl+C and the like
        for (int j = 0; j < 10; j++) if (j != i && shortcutKeys[j] == k && shortcutMods[j] == m) return Lang.T("Already used by: ", "Ya la usa: ") + ShortcutNames[j];
        string c = AltGrChar(m, k);
        return c == null ? null : Lang.T("With AltGr that types ", "Con AltGr esa escribe ") + c + Lang.T(", you would lose it", " y la perder\u00edas");
    }

    static string AltGrChar(int m, int k)
    {
        if ((m & CtrlAlt) != CtrlAlt) return null;
        var e = new byte[256]; e[0x11] = e[0x12] = 0x80; if ((m & ModShift) != 0) e[0x10] = 0x80;
        var b = new System.Text.StringBuilder(8); var d = InputLanguage.CurrentInputLanguage.Handle;
        int n = ToUnicodeEx((uint)k, MapVirtualKeyEx((uint)k, 0, d), e, b, 8, 4, d);
        return n == 0 || b.Length == 0 || char.IsControl(b[0]) ? null : b.ToString(0, 1);
    }

    static string KeysText(int m, Keys k)
    {
        string s = ((m & ModCtrl) != 0 ? "Ctrl+" : "") + ((m & ModAlt) != 0 ? "Alt+" : "") + ((m & ModShift) != 0 ? "Shift+" : "");
        switch (k)
        {
            case Keys.None: return s;
            case Keys.Right: return s + "\u2192"; case Keys.Left: return s + "\u2190"; case Keys.Up: return s + "\u2191"; case Keys.Down: return s + "\u2193";
            case Keys.Space: return s + Lang.T("Space", "Espacio"); case Keys.Return: return s + "Enter"; case Keys.Prior: return s + Lang.T("Page Up", "Re P\u00e1g"); case Keys.Next: return s + Lang.T("Page Down", "Av P\u00e1g");
            case Keys.Home: return s + Lang.T("Home", "Inicio"); case Keys.End: return s + Lang.T("End", "Fin"); case Keys.Insert: return s + "Insert"; case Keys.Delete: return s + Lang.T("Delete", "Supr"); case Keys.Back: return s + Lang.T("Backspace", "Retroceso");
        }
        if (k >= Keys.D0 && k <= Keys.D9) return s + (char)k;
        if (k >= Keys.NumPad0 && k <= Keys.NumPad9) return s + "Num " + (k - Keys.NumPad0);
        uint c = MapVirtualKeyEx((uint)k, 2, InputLanguage.CurrentInputLanguage.Handle) & 0xFFFF;
        return s + (k >= Keys.Oem1 && c > 32 ? ((char)c).ToString().ToUpper() : k.ToString());
    }

    void ToggleLike()
    {
        if (Json.Str(state, "id") == "") { NotifyPanel(Lang.T("Nothing playing", "Nada sonando")); return; }
        if (!Json.Bool(state, "signedIn")) { NotifyPanel(Lang.T("Sign in first: Settings, Account", "Inicia sesi\u00f3n en Ajustes, Cuenta")); return; }
        jobs.Add(() =>
        {
            Music.Call("toggleLike"); Thread.Sleep(250);
            state = Music.Call("state"); sinceState.Restart();
            NotifyPanel(Json.Bool(state, "liked") ? Lang.T("Liked", "Te gusta") : Lang.T("Like removed", "Quitada de me gusta"));
        });
    }

    void DrawShortcuts(Graphics g, Color accent)
    {
        for (int f = 0; f < 10; f++)
        {
            int i = ShortcutOrder[f]; var r = shortcutRows[f]; bool waiting = i == capturing;
            if (waiting || f == hoveredSetting - 60) using (var b = new SolidBrush(Color.FromArgb(18, Foreground))) using (var p = RoundedRect(r, 8 * scale)) g.FillPath(b, p);
            DrawText(g, ShortcutNames[i], fSmall, Foreground, new Rectangle(E(16), r.Y, E(200), r.Height), StringAlignment.Near);
            string x = KeysText(i, Lang.T("No shortcut", "Sin atajo"));
            if (waiting)
            {
                var k = ModifierKeys; x = KeysText(((k & Keys.Control) != 0 ? ModCtrl : 0) | ((k & Keys.Alt) != 0 ? ModAlt : 0) | ((k & Keys.Shift) != 0 ? ModShift : 0), Keys.None);
                x = x == "" ? Lang.T("Press the keys...", "Pulsa las teclas...") : x + "...";
            }
            else if (shortcutFailed[i]) x += Lang.T("  (taken)", "  (ocupado)");
            int wide = (int)Math.Ceiling(MeasureText(g, x)) + E(20); var c = new Rectangle(r.Right - E(8) - wide, r.Y + E(3), wide, r.Height - E(6));
            using (var p = RoundedRect(c, 6 * scale))
            {
                using (var b = new SolidBrush(shortcutKeys[i] == 0 && !waiting ? Color.FromArgb(0, ChipColor) : ChipColor)) g.FillPath(b, p);
                if (waiting) using (var pen = new Pen(accent, Math.Max(1, 1.5f * scale))) g.DrawPath(pen, p);
            }
            DrawText(g, x, fBody, waiting ? accent : shortcutFailed[i] ? Brand : shortcutKeys[i] == 0 ? Muted : Foreground, c, StringAlignment.Center);
        }
        string footer = panelNotice ?? (capturing >= 0 ? Lang.T("Esc cancels, Delete clears it", "Esc cancela, Supr lo quita") : Lang.T("Click one to change it", "Haz clic en uno para cambiarlo"));
        DrawText(g, footer, fBody, panelNotice != null ? Foreground : Muted, R(16, 409, 488, 20), StringAlignment.Near);
    }

    // ---------- Theme ----------

    // Background each theme goes to. The album art one keeps the previous color until the new art arrives.
    void CheckTheme()
    {
        if (theme != CoverTheme) TargetBackdrop = ThemeBackdrops[theme];
        else
        {
            var a = CurrentArt();
            if (a != null) TargetBackdrop = BackdropFor(a);
            else if (Json.Str(state, "id") == "" && pending == null) TargetBackdrop = ThemeBackdrops[theme];
        }
        Foreground = theme == LightTheme ? Color.FromArgb(26, 26, 30) : Color.FromArgb(245, 245, 247);
        Muted = Mix(TargetBackdrop, Foreground, theme == LightTheme ? 0.62f : 0.55f);
        if (menuTheme != theme) PaintMenu();
    }

    static Color BackdropFor(CoverArt a) { return a == null || a.Accent.IsEmpty ? ThemeBackdrops[CoverTheme] : Mix(Color.FromArgb(12, 12, 14), a.Accent, 0.22f); }

    static void DeriveColors()
    {
        FieldColor = Mix(Backdrop, Foreground, 0.06f); ChipColor = Mix(Backdrop, Foreground, 0.13f); Faint = Color.FromArgb(44, Foreground);
    }

    bool EaseTheme(float dt)
    {
        CheckTheme();
        if (!(fR.Advance(TargetBackdrop.R, dt, 0.16f, 0.3f) | fG.Advance(TargetBackdrop.G, dt, 0.16f, 0.3f) | fB.Advance(TargetBackdrop.B, dt, 0.16f, 0.3f)) && Backdrop == TargetBackdrop) return false;
        Backdrop = Color.FromArgb(Byte(fR.X), Byte(fG.X), Byte(fB.X)); DeriveColors();
        return true;
    }
    static int Byte(float v) { return (int)Math.Max(0, Math.Min(255, Math.Round(v))); }

    // Accent color: the chosen one or the album art's. Darkened in the light theme so it stays readable.
    static Color AccentFor(CoverArt a)
    {
        var c = fixedAccent > 0 ? Accents[fixedAccent] : a == null ? Color.Empty : a.Accent;
        if (c.IsEmpty) return Foreground;
        while (theme == LightTheme && c.R * 0.3 + c.G * 0.59 + c.B * 0.11 > 118) c = Color.FromArgb(c.R * 9 / 10, c.G * 9 / 10, c.B * 9 / 10);
        return c;
    }

    void PaintMenu()
    {
        menuTheme = theme;
        foreach (var l in new[] { menu.Items, mTimer.DropDown.Items })
            foreach (ToolStripItem i in l)
            {
                i.ForeColor = Foreground;
                var z = i.Tag as Icons.IconPainter; if (z != null) i.Image = Icons.ToImage(z, Foreground);
            }
    }

    void DrawLook(Graphics g, Color accent)
    {
        DrawText(g, Lang.T("Theme", "Tema"), fSmall, Foreground, R(16, 120, 200, 22), StringAlignment.Near);
        for (int i = 0; i < 6; i++)
        {
            // Each tile is a miniature card with its own colors.
            var r = themeTiles[i]; bool isLight = i == LightTheme;
            Color f = i == CoverTheme ? BackdropFor(CurrentArt()) : ThemeBackdrops[i], x = isLight ? Color.FromArgb(26, 26, 30) : Color.FromArgb(245, 245, 247);
            using (var p = RoundedRect(r, 10 * scale))
            {
                using (var b = new SolidBrush(f)) g.FillPath(b, p);
                using (var pen = new Pen(i == theme ? accent : Color.FromArgb(i == hoveredSetting - 40 ? 120 : 50, Foreground), i == theme ? 2 * scale : Math.Max(1, scale))) g.DrawPath(pen, p);
            }
            using (var b = new SolidBrush(i == CoverTheme ? AccentFor(CurrentArt()) : Mix(f, x, 0.2f))) using (var p = RoundedRect(new Rectangle(r.X + E(12), r.Y + E(12), E(24), E(24)), 5 * scale)) g.FillPath(b, p);
            using (var b = new SolidBrush(Mix(f, x, 0.85f))) using (var p = RoundedRect(new Rectangle(r.X + E(44), r.Y + E(15), E(64), E(6)), 3 * scale)) g.FillPath(b, p);
            using (var b = new SolidBrush(Mix(f, x, 0.4f))) using (var p = RoundedRect(new Rectangle(r.X + E(44), r.Y + E(27), E(42), E(5)), 2.5f * scale)) g.FillPath(b, p);
            DrawText(g, ThemeNames[i], fSmall, x, new Rectangle(r.X + E(12), r.Y + E(44), r.Width - E(24), E(20)), StringAlignment.Near);
        }
        DrawText(g, Lang.T("Accent color", "Color de acento"), fSmall, Foreground, R(16, 318, 200, 22), StringAlignment.Near);
        for (int i = 0; i < 8; i++)
        {
            var r = accentChips[i]; var c = Accents[i];
            if (i == 0) { Icons.Disc(g, r, ChipColor); Icons.MusicNote(g, CenterIn(r, 15), Foreground); } else Icons.Disc(g, r, c);
            if (i == fixedAccent || i == hoveredSetting - 50)
                using (var pen = new Pen(i == fixedAccent ? Foreground : Color.FromArgb(90, Foreground), 2 * scale)) g.DrawEllipse(pen, RectangleF.Inflate(r, 3.5f * scale, 3.5f * scale));
        }
        DrawText(g, fixedAccent == 0 ? Lang.T("Follows each song's album art", "Seg\u00fan la car\u00e1tula de cada canci\u00f3n") : Lang.T("The same for every song", "El mismo para todas las canciones"), fBody, Muted, R(16, 388, 340, 20), StringAlignment.Near);
    }

    // ---------- Account ----------

    const int AccountPage = 3;

    // An empty list because there is no account: clicking it goes to sign in.
    bool OffersSignIn { get { var l = rows; return session == 0 && l != null && l.Count == 0 && (viewKind == "playlists" || viewKind == "pick"); } }

    bool CheckSession()
    {
        var e = Music.Call("state"); state = e; sinceState.Restart();
        session = Json.Bool(e, "signedIn") ? 1 : 0;
        return session == 1;
    }

    // Nothing from one account may show up in the next one.
    void ForgetAccount() { account = null; accountFailed = confirmSignOut = false; recommended = myLists = null; }

    void ResetLists() { ForgetAccount(); picking = creating = false; openedList = null; toAdd = null; text = ""; searchAt = -1; NewView("songs"); if (panel && !showSettings) ShowTab(); }

    void OpenAccount()
    {
        page = AccountPage; confirmSignOut = false;
        Redraw();
        if (accountBusy == null && session != 0 && account == null) LoadAccount();
    }

    void LoadAccount()
    {
        AccountJob(Lang.T("Loading...", "Cargando..."), () =>
        {
            accountFailed = false;
            try { WithMusic(() => { if (CheckSession()) account = Music.Call("account"); }); notice = null; }
            catch (Exception) { accountFailed = true; }
        });
    }

    void SignIn()
    {
        resting = null; // no need to wake the browser just to close it
        AccountJob(Lang.T("Sign in in the window, then close it", "Inicia sesi\u00f3n en la ventana y ci\u00e9rrala al terminar"), () =>
        {
            notice = Lang.T("Signing in...", "Iniciando sesi\u00f3n...");
            state = null;
            Music.Login();
            WithMusic(() => CheckSession());
            notice = null;
            BeginInvoke((Action)(() => { ResetLists(); if (session == 1) LoadAccount(); }));
            NotifyPanel(session == 1 ? Lang.T("Signed in", "Sesi\u00f3n iniciada") : Lang.T("You did not sign in", "No se inici\u00f3 sesi\u00f3n"));
        });
        OpenPanel(false); // leaves room for the sign-in window
    }

    void SignOut()
    {
        resting = null; // no need to wake the browser just to close it
        AccountJob(Lang.T("Signing out...", "Cerrando sesi\u00f3n..."), () =>
        {
            Music.Logout();
            state = null; session = 0; playingWanted = -1; notice = Lang.T("Music is closed", "Musica cerrada");
            BeginInvoke((Action)ResetLists);
            NotifyPanel(Lang.T("Signed out", "Sesi\u00f3n cerrada"));
        });
    }

    void AccountJob(string what, Action a)
    {
        if (accountBusy != null) return;
        accountBusy = what; Redraw();
        jobs.Add(() =>
        {
            try { a(); }
            catch (Exception e) { NotifyPanel(e.Message); }
            finally { accountBusy = null; }
        });
    }

    // Text of each button, or null when it is not there. "Cancel" takes the place of "Sign out", so a double click does not confirm.
    string AccountButton(int i)
    {
        if (accountBusy != null) return null;
        if (confirmSignOut) return i == 0 ? Lang.T("Cancel", "Cancelar") : Lang.T("Yes, sign out", "S\u00ed, cerrar sesi\u00f3n");
        if (session == 1) return i == 0 ? Lang.T("Sign out", "Cerrar sesi\u00f3n") : null;
        if (session == 0) return i == 0 ? Lang.T("Sign in", "Iniciar sesi\u00f3n") : null;
        return i == 0 ? (accountFailed ? Lang.T("Try again", "Reintentar") : Lang.T("Open", "Abrir")) : null;
    }

    void ClickAccount(int i)
    {
        if (confirmSignOut) { confirmSignOut = false; if (i == 1) SignOut(); }
        else if (session == 1) confirmSignOut = true;
        else if (session == 0) SignIn();
        else LoadAccount();
        Redraw();
    }

    void DrawAccount(Graphics g, Color accent)
    {
        var a = account; var art = a == null ? null : GetCover(Json.Str(a, "img"));
        DrawCover(g, R(16, 128, 50, 50), art == null ? null : art.Large, 9 * scale);
        string name = accountBusy ?? (session == 0 ? Lang.T("You are not signed in", "No has iniciado sesi\u00f3n")
            : session < 0 ? (accountFailed ? Lang.T("Could not load it", "No se pudo cargar") : Lang.T("Music is closed", "Musica cerrada")) : a != null ? Json.Str(a, "name") : Lang.T("Signed in", "Sesi\u00f3n iniciada"));
        string sub = accountBusy != null ? "" : session == 0 ? Lang.T("Sign in to see your playlists and like songs", "Inicia sesi\u00f3n para ver tus playlists y marcar me gusta")
            : a != null ? Json.Str(a, "handle") : accountFailed ? Lang.T("Could not load the name of the account", "No se pudo cargar el nombre de la cuenta") : "";
        DrawText(g, name, fTitle, Foreground, R(78, 131, 426, 22), StringAlignment.Near);
        DrawText(g, sub, fBody, Muted, R(78, 153, 426, 20), StringAlignment.Near);
        for (int i = 0; i < 2; i++)
        {
            string x = AccountButton(i); var r = accountButtons[i];
            if (x == null) continue;
            bool danger = confirmSignOut && i == 1;
            using (var b = new SolidBrush(danger ? Brand : hoveredSetting == 80 + i ? Faint : ChipColor)) using (var p = RoundedRect(r, r.Height / 2f)) g.FillPath(b, p);
            DrawText(g, x, fSmall, danger ? Color.White : Foreground, r, StringAlignment.Center);
        }
        string footer = panelNotice ?? (confirmSignOut ? Lang.T("The music will stop. Your settings are kept.", "La m\u00fasica se detendr\u00e1. Tus ajustes se conservan.")
            : session == 0 && accountBusy == null ? Lang.T("You sign in on Google's own page. ytm-island never sees your password.", "Inicias sesi\u00f3n en la p\u00e1gina de Google. ytm-island nunca ve tu contrase\u00f1a.") : "");
        DrawText(g, footer, fBody, panelNotice != null ? Foreground : Muted, R(16, 236, 488, 20), StringAlignment.Near);
    }

    // ---------- Settings ----------

    void OpenSettings()
    {
        if (!Visible) ToggleVisible();
        if (clickThrough) ToggleClickThrough(); // otherwise they could not be clicked
        StopTyping();
        showSettings = panel = true; hoveredSetting = -1; startsWithWindows = StartsWithWindows(); ReadBrowserName();
        if (page == AccountPage) OpenAccount();
        HoldOpen();
    }

    static int Clamp(int i, int v) { return Math.Max(Minimum[i], Math.Min(Maximum[i], v)); }
    int SettingValue(int i) { return i == dragging ? dragValue : i == 0 ? sizePercent : i == 1 ? edgeDistance : opacity; }

    // What is under the mouse: 0-2 sliders, 3 back, 4 reset, 5 lyrics, 6-8 game mode, 9 start with Windows, 10-15 spots on the mini screen, 16 rest, 17 browser, 30-32 pages, 40-45 themes, 50-57 accents, 60-69 shortcuts, 80-81 account.
    int SettingAt(Point p)
    {
        if (page != AccountPage && resetArea.Contains(p)) return 4;
        if (R(8, 84, 96, 30).Contains(p)) return 3;
        for (int i = 0; i < 4; i++) if (pageTabs[i].Contains(p)) return 30 + i;
        if (page == AccountPage)
        {
            for (int i = 0; i < 2; i++) if (AccountButton(i) != null && accountButtons[i].Contains(p)) return 80 + i;
            return -1;
        }
        if (page == 2)
        {
            for (int i = 0; i < 10; i++) if (shortcutRows[i].Contains(p)) return 60 + i;
            return -1;
        }
        if (page == 1)
        {
            for (int i = 0; i < 6; i++) if (themeTiles[i].Contains(p)) return 40 + i;
            for (int i = 0; i < 8; i++) if (Rectangle.Inflate(accentChips[i], E(6), E(6)).Contains(p)) return 50 + i;
            return -1;
        }
        for (int i = 0; i < 3; i++) if (Rectangle.Inflate(settingBars[i], E(10), E(4)).Contains(p)) return i;
        if (R(8, 359, 212, 31).Contains(p)) return 5;
        if (R(232, 359, 280, 31).Contains(p)) return 17;
        if (R(8, 391, 212, 31).Contains(p)) return 9;
        if (R(232, 391, 280, 31).Contains(p)) return 16;
        for (int i = 0; i < 3; i++) { if (modeAreas[i].Contains(p)) return 6 + i; if (languageAreas[i].Contains(p)) return 20 + i; }
        if (!miniScreen.Contains(p)) return -1;
        return 10 + Math.Min(2, (p.X - miniScreen.X) * 3 / miniScreen.Width) + (p.Y - miniScreen.Y > miniScreen.Height / 2 ? 3 : 0);
    }

    void ClickSetting(Point p)
    {
        int a = SettingAt(p);
        if (capturing >= 0) { bool sameOne = a == 60 + Array.IndexOf(ShortcutOrder, capturing); StopTyping(); if (sameOne) return; }
        if (a < 80) confirmSignOut = false;
        if (a == 3) OpenPanel(true);
        else if (a == 4 && page == 2) { DefaultShortcuts(); SaveShortcuts(); RegisterShortcuts(); NotifyPanel(Lang.T("Default shortcuts restored", "Atajos originales")); }
        else if (a == 4)
        {
            sizePercent = 100; edgeDistance = 8; opacity = 100; lyricsInPill = false; restWhenPaused = true; gameMode = 1; theme = fixedAccent = 0;
            UpdateLayout(); MoveIsland(1);
        }
        else if (a == 5) { lyricsInPill = !lyricsInPill; SaveSettings(); Redraw(); }
        else if (a >= 6 && a <= 8) { gameMode = a - 6; SaveSettings(); Redraw(); }
        else if (a == 9) SetStartsWithWindows(!startsWithWindows);
        else if (a >= 80) ClickAccount(a - 80);
        else if (a >= 60) { capturing = ShortcutOrder[a - 60]; panelNotice = null; ReleaseShortcuts(); StartTyping(); }
        else if (a >= 50) { fixedAccent = a - 50; SaveSettings(); Redraw(); }
        else if (a >= 40) { theme = a - 40; SaveSettings(); Redraw(); }
        else if (a == 30 + AccountPage) OpenAccount();
        else if (a >= 30) { page = a - 30; Redraw(); }
        else if (a >= 20) { try { Lang.Choose(Lang.Choices[a - 20]); } catch (Exception) { NotifyPanel(Lang.T("Could not save it", "No se pudo guardar")); } ApplyLanguage(); }
        else if (a == 16) { restWhenPaused = !restWhenPaused; SaveSettings(); Redraw(); }
        else if (a == 17) OpenBrowserMenu();
        else if (a >= 10) MoveIsland(a - 10);
        else if (a >= 0) { dragging = a; DragTo(p.X); }
    }

    void DragTo(int x)
    {
        int i = dragging; var r = settingBars[i];
        double v = Minimum[i] + (Maximum[i] - Minimum[i]) * (double)(x - r.X) / r.Width;
        dragValue = Clamp(i, (int)Math.Round(v / StepSize[i]) * StepSize[i]);
        if (i == 2) opacity = dragValue;
        Redraw();
    }

    // Size and distance move the slider under the mouse, so they apply on release.
    void ReleaseMouse()
    {
        int i = dragging, v = dragValue;
        if (i < 0) return;
        dragging = -1;
        if (i == 0 && v != sizePercent) { sizePercent = v; UpdateLayout(); PlaceWindow(); HoldOpen(); }
        if (i == 1 && v != edgeDistance) { edgeDistance = v; PlaceWindow(true); HoldOpen(); }
        SaveSettings(); Redraw();
    }

    void DrawSettings(Graphics g)
    {
        var art = CurrentArt(); var accent = AccentFor(art);
        Icons.BackArrow(g, new RectangleF(E(12), E(91), E(16), E(16)), hoveredSetting == 3 ? Foreground : Muted);
        DrawText(g, Lang.T("Settings", "Ajustes"), fTitle, Foreground, R(34, 86, 200, 26), StringAlignment.Near);
        if (page != AccountPage) DrawText(g, Lang.T("Reset", "Restablecer"), fBody, hoveredSetting == 4 ? Foreground : Muted, resetArea, StringAlignment.Far);
        for (int i = 0; i < 4; i++)
        {
            if (i == page) using (var b = new SolidBrush(ChipColor)) using (var p = RoundedRect(pageTabs[i], pageTabs[i].Height / 2f)) g.FillPath(b, p);
            DrawText(g, i == 0 ? "General" : i == 1 ? Lang.T("Look", "Aspecto") : i == 2 ? Lang.T("Shortcuts", "Atajos") : Lang.T("Account", "Cuenta"), fSmall, i == page || i == hoveredSetting - 30 ? Foreground : Muted, pageTabs[i], StringAlignment.Center);
        }
        if (page == 1) { DrawLook(g, accent); return; }
        if (page == 2) { DrawShortcuts(g, accent); return; }
        if (page == AccountPage) { DrawAccount(g, accent); return; }
        for (int i = 0; i < 3; i++)
        {
            var r = settingBars[i]; int v = SettingValue(i); double n = (v - Minimum[i]) / (double)(Maximum[i] - Minimum[i]);
            DrawText(g, SettingNames[i], fSmall, Foreground, new Rectangle(E(16), r.Y, E(130), r.Height), StringAlignment.Near);
            DrawBar(g, new RectangleF(r.X, r.Y + r.Height / 2f - 1.5f * scale, r.Width, 3 * scale), n, accent);
            float m = (i == hoveredSetting || i == dragging ? 7 : 6) * scale;
            Icons.Disc(g, new RectangleF(r.X + (float)(r.Width * n) - m, r.Y + r.Height / 2f - m, m * 2, m * 2), Foreground);
            DrawText(g, v + (i == 1 ? " px" : " %"), fBody, Muted, new Rectangle(r.Right + E(16), r.Y, E(508) - r.Right - E(16), r.Height), StringAlignment.Far);
        }
        DrawText(g, Lang.T("Position", "Posici\u00f3n"), fSmall, Foreground, new Rectangle(E(16), miniScreen.Y, E(130), E(22)), StringAlignment.Near);
        DrawText(g, PlaceNames[position], fBody, Muted, new Rectangle(E(16), miniScreen.Y + E(20), E(130), E(20)), StringAlignment.Near);
        using (var p = RoundedRect(miniScreen, 10 * scale))
        {
            using (var b = new SolidBrush(FieldColor)) g.FillPath(b, p);
            using (var pen = new Pen(Faint, Math.Max(1, scale))) g.DrawPath(pen, p);
        }
        for (int i = 0; i < 6; i++)
        {
            int col = i % 3; float wide = 44 * scale, thick = 9 * scale, mg = 9 * scale;
            var r = new RectangleF(col == 0 ? miniScreen.X + mg : col == 1 ? miniScreen.X + (miniScreen.Width - wide) / 2 : miniScreen.Right - mg - wide, i < 3 ? miniScreen.Y + mg : miniScreen.Bottom - mg - thick, wide, thick);
            using (var b = new SolidBrush(i == position ? accent : Color.FromArgb(i == hoveredSetting - 10 ? 110 : 36, Foreground))) using (var p = RoundedRect(r, thick / 2)) g.FillPath(b, p);
        }
        DrawChoice(g, modeAreas, Lang.T("Game mode", "Modo juego"), ModeNames, gameMode, hoveredSetting - 6);
        DrawChoice(g, languageAreas, Lang.T("Language", "Idioma"), LanguageNames, Array.IndexOf(Lang.Choices, Lang.Choice), hoveredSetting - 20);
        DrawSwitch(g, lyricsSwitch, Lang.T("Lyrics in the pill", "Letra en la pastilla"), lyricsInPill, hoveredSetting == 5, accent);
        DrawSwitch(g, startupSwitch, Lang.T("Start with Windows", "Iniciar con Windows"), startsWithWindows, hoveredSetting == 9, accent);
        DrawSwitch(g, restSwitch, Lang.T("Free memory when paused", "Liberar memoria en pausa"), restWhenPaused, hoveredSetting == 16, accent, 240);
        DrawText(g, Lang.T("Browser", "Navegador"), fSmall, Foreground, R(240, 364, 90, 22), StringAlignment.Near);
        DrawText(g, browserName, fSmall, hoveredSetting == 17 ? Foreground : Muted, R(330, 364, 174, 22), StringAlignment.Far);
    }

    // ---------- Browser ----------

    void ReadBrowserName()
    {
        var b = Browsers.Current;
        browserName = b == null ? Lang.T("None", "Ninguno") : b.Name;
    }

    void OpenBrowserMenu()
    {
        if (accountBusy != null) return; // the sign-in window is open
        wasPressed = true;
        browserMenu.Items.Clear();
        var chosen = Browsers.Find(Browsers.Choice); var auto = Browsers.Automatic;
        AddBrowser(Lang.T("Automatic", "Autom\u00e1tico") + (auto == null ? "" : " (" + auto.Name + ")"), "auto", chosen == null);
        foreach (var b in Browsers.All) AddBrowser(b.Name, b.Id, chosen != null && chosen.Id == b.Id);
        var size = browserMenu.GetPreferredSize(Size.Empty); var r = R(232, 359, 280, 31);
        browserMenu.Show(PointToScreen(new Point(X0 + r.Right - size.Width, Y0 + r.Y - (AtBottom ? PanelLift : 0) - size.Height)));
    }

    void AddBrowser(string name, string id, bool chosen)
    {
        browserMenu.Items.Add(new ToolStripMenuItem(name.Replace("&", "&&"), null, (s, e) => { if (!chosen) UseBrowser(id); }) { ForeColor = Foreground, Padding = new Padding(0, E(3), 0, E(3)), Checked = chosen });
    }

    // Closes the music in the previous browser and, if there was any, opens it again in the new one with the same song.
    void UseBrowser(string id)
    {
        var was = resting; resting = null; // no need to wake the browser just to close it
        AccountJob(Lang.T("Changing browser...", "Cambiando de navegador..."), () =>
        {
            var song = was ?? (state == null ? null : Music.Call("snapshot"));
            Music.UseBrowser(id);
            state = null; session = -1;
            BeginInvoke((Action)(() => { ReadBrowserName(); ResetLists(); }));
            if (song != null) { resting = song; WakeUp(); }
            else notice = Lang.T("Music is closed", "Musica cerrada");
            NotifyPanel(Lang.T("Each browser has its own session", "Cada navegador tiene su propia sesi\u00f3n"));
        });
    }

    void DrawChoice(Graphics g, Rectangle[] areas, string name, string[] options, int chosen, int hovered)
    {
        DrawText(g, name, fSmall, Foreground, new Rectangle(E(16), areas[0].Y, E(130), areas[0].Height), StringAlignment.Near);
        for (int i = 0; i < areas.Length; i++)
        {
            if (i == chosen || i == hovered) using (var b = new SolidBrush(i == chosen ? ChipColor : FieldColor)) using (var p = RoundedRect(areas[i], areas[i].Height / 2f)) g.FillPath(b, p);
            DrawText(g, options[i], fSmall, i == chosen || i == hovered ? Foreground : Muted, areas[i], StringAlignment.Center);
        }
    }

    static readonly string[] LanguageNames = { "Auto", "English", "Espa\u00f1ol" };

    // Everything painted asks Lang.T each time. This refreshes the texts that are stored.
    void ApplyLanguage()
    {
        foreach (var t in menuTexts) t.Item1.Text = Lang.T(t.Item2, t.Item3);
        UpdateMenuTexts(); UpdateMenuKeys();
        if (state == null && Music.OnlyIfOpen) notice = Lang.T("Music is closed", "Musica cerrada");
        panelNotice = null;
        if (panel && !picking && !creating && openedList == null && text == "") ShowTab(); // its message when empty
        Redraw();
    }

    void DrawSwitch(Graphics g, Rectangle r, string name, bool enable, bool hovered, Color accent, int labelX = 16)
    {
        DrawText(g, name, fSmall, Foreground, new Rectangle(E(labelX), r.Y, r.X - E(labelX + 6), r.Height), StringAlignment.Near);
        using (var b = new SolidBrush(enable ? accent : Color.FromArgb(hovered ? 70 : 54, Foreground))) using (var p = RoundedRect(r, r.Height / 2f)) g.FillPath(b, p);
        int knob = E(16), gap = (r.Height - knob) / 2;
        Icons.Disc(g, new RectangleF(enable ? r.Right - gap - knob : r.X + gap, r.Y + gap, knob, knob), enable ? TargetBackdrop : Foreground);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        lastMove = uptime.ElapsedMilliseconds;
        if (hoverStart < 0) { hoverStart = lastMove; animating = true; wake.Set(); }
        var p = Local(e.Location);
        if (draggingVolume) { VolumeAt(p.X); return; }
        if (dragging >= 0) { DragTo(p.X); return; }
        if (pressedRow >= 0) { DragRowTo(p.Y); return; }
        int fit = panel && p.Y >= E(CardHeight) ? showSettings ? SettingAt(p) : gearArea.Contains(p) ? 20 : -1 : -1;
        if (fit != hoveredSetting) { hoveredSetting = fit; Redraw(); }
        int b = reveal.X > 0.6f ? ButtonAt(p) : -1, f = panel ? RowAt(p) : -1; bool onMore = f >= 0 && OnMore(p);
        int z = panel && OnHeader(p) ? (openedList != null || picking ? 0 : TabAt(p)) : -1;
        if (b != active || f != activeRow || onMore != hoveredMore || z != hoveredTab) { hoveredTab = z; active = b; activeRow = f; hoveredMore = onMore; Redraw(); }
    }

    protected override void OnMouseUp(MouseEventArgs e) { if (e.Button == MouseButtons.Left) ReleaseRow(); draggingVolume = false; ReleaseMouse(); }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        var p = Local(PointToClient(Cursor.Position));
        if (panel && showSettings && p.Y >= E(CardHeight)) return;
        if (panel && p.Y >= E(CardHeight)) ScrollTo(scrollTarget - e.Delta / 120f * E(RowHeight) * 1.5f);
        else Volume(e.Delta > 0 ? 5 : -5);
    }

    void ScrollTo(float y)
    {
        var l = rows; if (viewKind == "lyrics") manualUntil = uptime.ElapsedMilliseconds + 4000;
        float total = viewKind == "lyrics" ? LyricsHeight() : (l == null ? 0 : l.Count) * E(RowHeight);
        scrollTarget = Math.Max(0, Math.Min(Math.Max(0, total - ListArea.Height), y));
        Redraw();
    }

    // ---------- Panel and keyboard ----------

    void OpenPanel(bool enable)
    {
        if (creating) text = "";
        picking = creating = false;
        panel = enable; if (enable) showSettings = false;
        if (!enable) StopTyping();
        else
        {
            hover = true; lastMove = uptime.ElapsedMilliseconds; if (hoverStart < 0) hoverStart = lastMove;
            if (text == "" && openedList == null) ShowTab();
        }
        Redraw();
    }

    void StartTyping()
    {
        if (!typing) { previousWindow = GetForegroundWindow(); typing = true; }
        SetForegroundWindow(Handle); // the only moment focus is taken
        Redraw();
    }

    void StopTyping()
    {
        if (!typing) return;
        typing = false; EndCapture();
        if (GetForegroundWindow() == Handle && previousWindow != IntPtr.Zero) SetForegroundWindow(previousWindow); // back to the game
        lastMove = uptime.ElapsedMilliseconds;
        Redraw();
    }

    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); typing = false; EndCapture(); Redraw(); }

    void SetQuery(string t)
    {
        text = t;
        if (creating) { Redraw(); return; } // it is a name, not a search
        picking = false;
        if (t.Trim() == "") { searchAt = -1; if (openedList != null) OpenList(openedList); else ShowTab(); }
        else searchAt = uptime.ElapsedMilliseconds + 320; // searches when you stop typing
        Redraw();
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (typing && capturing < 0 && !char.IsControl(e.KeyChar) && text.Length < 120) SetQuery(text + e.KeyChar);
        e.Handled = true;
    }

    protected override bool ProcessCmdKey(ref Message m, Keys k)
    {
        if (capturing >= 0) { CaptureKeys(k); return true; }
        if (!typing) return base.ProcessCmdKey(ref m, k);
        var l = rows;
        switch (k)
        {
            case Keys.Escape: if (creating) BackFromTargets(); else if (text != "") SetQuery(""); else StopTyping(); return true;
            case Keys.Back: if (text != "") SetQuery(text.Substring(0, text.Length - 1)); return true;
            case Keys.Control | Keys.Back: SetQuery(text.TrimEnd().Contains(" ") ? text.TrimEnd().Substring(0, text.TrimEnd().LastIndexOf(' ') + 1) : ""); return true;
            case Keys.Control | Keys.V: try { SetQuery((text + Clipboard.GetText().Replace("\r", " ").Replace("\n", " ")).Substring(0, Math.Min(120, text.Length + Clipboard.GetText().Length))); } catch { } return true;
            case Keys.Up: case Keys.Down:
                if (l == null || l.Count == 0) return true;
                activeRow = Math.Max(0, Math.Min(l.Count - 1, activeRow + (k == Keys.Down ? 1 : -1))); hoveredMore = false;
                int y = activeRow * E(RowHeight), tall = ListArea.Height;
                if (y < scrollTarget) ScrollTo(y); else if (y + E(RowHeight) > scrollTarget + tall) ScrollTo(y + E(RowHeight) - tall);
                Redraw(); return true;
            case Keys.Enter:
                if (creating) { CreateList(); return true; }
                if (searchAt >= 0) { searchAt = -1; SearchFor(); }
                else if (!loading && l != null && l.Count > 0) { bool isSong = viewKind != "playlists" && viewKind != "pick"; PickItem(Math.Max(0, Math.Min(l.Count - 1, activeRow))); if (isSong) StopTyping(); }
                return true;
        }
        return base.ProcessCmdKey(ref m, k);
    }

    void SearchFor()
    {
        var q = text.Trim();
        if (q == "") return;
        emptyMessage = Lang.T("No results", "Sin resultados");
        RequestList("songs", false, () => Music.Items("search", q), null);
    }

    void ShowTab()
    {
        switch (activeTab)
        {
            case ForYouTab:
                emptyMessage = Lang.T("YouTube sent no recommendations", "YouTube no envio recomendaciones");
                if (recommended != null) ShowList("songs", recommended);
                else RequestList("songs", false, () => Music.Items("recommended"), l => recommended = l);
                break;
            case PlaylistsTab:
                bool cached = myLists != null;
                if (cached) ShowList("playlists", myLists); // shown instantly and refreshed in the background
                RequestList("playlists", cached, () =>
                {
                    bool signedIn = CheckSession();
                    emptyMessage = signedIn ? Lang.T("You have no playlists", "No tienes playlists") : Lang.T("Click here to sign in", "Haz clic aqu\u00ed para iniciar sesi\u00f3n");
                    return signedIn ? Music.Items("playlists") : new List<Item>();
                }, l => myLists = l);
                break;
            case QueueTab: ShowQueue(false); break;
            case LyricsTab:
                NewView("lyrics"); loading = false; manualUntil = -10000;
                if (lyrics != null && lyrics.Failed) requestedLyrics = null; // try again
                RequestLyrics(Json.Str(state, "id"));
                break;
        }
    }

    void ShowQueue(bool refresh)
    {
        emptyMessage = Lang.T("The queue is empty", "La cola esta vacia");
        RequestList("queue", refresh, () => Music.Items("queue"), null, () =>
        {
            // When it opens, scroll to the song that is playing.
            if (!refresh) { scrollTarget = 0; ScrollTo(((int)Json.Num(state, "index") - 1) * E(RowHeight)); scroll.X = scrollTarget; }
        });
    }

    // ---------- Lyrics ----------

    void RequestLyrics(string id)
    {
        if (id == "" || requestedLyrics == id) return;
        requestedLyrics = id;
        jobs.Add(() =>
        {
            if (requestedLyrics != id) return;
            var n = new LyricsData { Id = id };
            try
            {
                var r = Music.Call("lyrics", id); var x = new List<string>(); var t = new List<double>();
                foreach (var o in Json.AsArray(Json.Get(r, "lines"))) { x.Add(Json.Str(o, "x").Trim()); t.Add(Json.Num(o, "t")); }
                n.X = x.ToArray(); n.T = t.ToArray(); n.Synced = Json.Bool(r, "synced");
                n.Source = Json.Str(r, "source").Replace("Fuente: ", "").Replace("Source: ", "");
            }
            catch (Exception) { n.Failed = true; }
            lyrics = n;
        });
    }

    // Lyrics of what is playing, or null if they have not arrived.
    LyricsData CurrentLyrics() { var l = lyrics; return l != null && pending == null && l.Id == Json.Str(state, "id") ? l : null; }

    int LineFor(LyricsData l)
    {
        double t = CurrentTime() + 0.15; int n = -1; // slightly early: easier to read
        while (n + 1 < l.T.Length && l.T[n + 1] <= t) n++;
        return n;
    }

    float LyricsHeight()
    {
        var l = CurrentLyrics();
        if (l == null || l.X.Length == 0) return 0;
        if (measuredLyrics == l && lyricsScale == scale) return lyricsY[l.X.Length];
        bool other = measuredLyrics != l;
        measuredLyrics = l; lyricsScale = scale; lyricsY = new float[l.X.Length + 1];
        SetQuality(measurer);
        float y = E(6);
        for (int i = 0; i < l.X.Length; i++)
        {
            lyricsY[i] = y;
            y += l.X[i] == "" ? E(16) : (float)Math.Ceiling(measurer.MeasureString(l.X[i], fLyrics, LyricsWidth, LyricsFormat).Height) + E(10);
        }
        lyricsY[l.X.Length] = y + E(6);
        if (other) { scrollTarget = scroll.X = 0; liveLine.X = Math.Max(0, l.Synced ? LineFor(l) : 0); manualUntil = -10000; }
        return lyricsY[l.X.Length];
    }
    int LyricsWidth { get { return ListArea.Width - E(24); } }
    static readonly StringFormat LyricsFormat = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.Word };

    int LineAt(float y)
    {
        var l = CurrentLyrics();
        if (l == null || !l.Synced || LyricsHeight() == 0) return -1;
        for (int i = 0; i < l.X.Length; i++) if (y >= lyricsY[i] && y < lyricsY[i + 1]) return l.X[i] == "" ? -1 : i;
        return -1;
    }

    // Keeps the current line at a third of the height.
    bool FollowLyrics(long t, float dt)
    {
        var l = CurrentLyrics(); float total = LyricsHeight();
        if (total == 0 || !l.Synced) return false;
        int n = LineFor(l), tall = ListArea.Height;
        if (t > manualUntil) scrollTarget = n < 0 ? 0 : Math.Max(0, Math.Min(Math.Max(0, total - tall), lyricsY[n] - tall * 0.34f));
        return liveLine.Advance(n, dt, 0.09f, 0.01f);
    }

    // The line being sung, for the pill. On a new song the title is shown first.
    void CheckLine(long t)
    {
        string x = null; var l = lyricsInPill && panelNotice == null && IsPlaying() && t - songChangedAt > 3000 ? CurrentLyrics() : null;
        if (l != null && l.Synced) { int n = LineFor(l); if (n >= 0 && l.X[n].Trim('\u266a', '\u266b', ' ') != "") x = l.X[n]; }
        if (x == pillLine && lineScale == scale) return;
        if (x != pillLine) lineChangedAt = t;
        pillLine = x; lineScale = scale;
        if (x != null) { SetQuality(measurer); lineWidth = measurer.MeasureString(x, fPill, 9999, StringFormat.GenericTypographic).Width; }
        dirty = true;
    }

    static Color Mix(Color a, Color b, float k) { return Color.FromArgb((int)(a.R + (b.R - a.R) * k), (int)(a.G + (b.G - a.G) * k), (int)(a.B + (b.B - a.B) * k)); }

    void DrawLyrics(Graphics g, Rectangle area)
    {
        var l = CurrentLyrics();
        string emptyText = Json.Str(state, "id") == "" && pending == null ? Lang.T("Play a song to see its lyrics", "Pon una canci\u00f3n para ver su letra") : l == null ? Lang.T("Looking for lyrics...", "Buscando la letra...") : l.Failed ? Lang.T("Could not load the lyrics", "No se pudo cargar la letra") : l.X.Length == 0 ? Lang.T("YouTube has no lyrics for this song", "Esta canci\u00f3n no tiene letra en YouTube") : null;
        if (emptyText != null) { DrawText(g, emptyText, fBody, Muted, new Rectangle(area.X, area.Y, area.Width, E(80)), StringAlignment.Center); return; }
        LyricsHeight();
        Color unlit = Mix(TargetBackdrop, Foreground, theme == LightTheme ? 0.45f : 0.39f), readColor = Mix(TargetBackdrop, Foreground, 0.87f);
        for (int i = 0; i < l.X.Length; i++)
        {
            float y = area.Y + (float)Math.Round(lyricsY[i] - scroll.X);
            if (y > area.Bottom) break;
            if (l.X[i] == "" || area.Y + lyricsY[i + 1] - scroll.X < area.Y) continue;
            var c = l.Synced ? Mix(i == activeRow ? Muted : unlit, Foreground, Math.Max(0, 1 - Math.Abs(i - liveLine.X))) : readColor;
            using (var b = new SolidBrush(c)) g.DrawString(l.X[i], fLyrics, b, new RectangleF(area.X + E(10), y, LyricsWidth, lyricsY[i + 1] - lyricsY[i]), LyricsFormat);
        }
        // Fades out at the top and bottom.
        int f = E(22);
        if (scroll.X > 1) using (var b = new LinearGradientBrush(new Rectangle(area.X, area.Y - 1, area.Width, f + 1), Backdrop, Color.FromArgb(0, Backdrop), 90f)) g.FillRectangle(b, area.X, area.Y, area.Width, f);
        using (var b = new LinearGradientBrush(new Rectangle(area.X, area.Bottom - f - 1, area.Width, f + 1), Color.FromArgb(0, Backdrop), Backdrop, 90f)) g.FillRectangle(b, area.X, area.Bottom - f, area.Width, f);
    }

    void OpenList(Item it)
    {
        openedList = it; emptyMessage = Lang.T("Empty playlist", "Playlist vacia");
        int v = NewView("songs");
        RequestPage(it, "", v, 0);
    }

    // Each page is its own task: pause, volume, etc. are handled in between.
    void RequestPage(Item it, string key, int v, int n)
    {
        jobs.Add(() =>
        {
            if (v != version) return;
            object r = null;
            try { WithMusic(() => { r = Music.Call("playlistPage", it.Id, key); }); }
            catch (Exception) { NotifyPanel(Lang.T("Could not load all of it", "No se pudo cargar completa")); }
            if (v != version) return;
            var l = new List<Item>(rows ?? new List<Item>());
            l.AddRange(Music.ToItems(Json.Get(r, "items")));
            rows = l; loading = false; Redraw();
            var more = Json.Str(r, "more");
            if (more != "" && n < 30) RequestPage(it, more, v, n + 1);
        });
    }

    int NewView(string t)
    {
        viewKind = t; loading = true; rows = null; scrollTarget = 0; scroll.X = 0; activeRow = -1;
        Redraw();
        return ++version;
    }

    void ShowList(string t, List<Item> l) { NewView(t); rows = l; loading = false; }

    // Requests a list in the background. If the view changes meanwhile, the response is kept but not shown.
    void RequestList(string t, bool silent, Func<List<Item>> f, Action<List<Item>> remember, Action onShown = null)
    {
        int v = silent ? version : NewView(t);
        jobs.Add(() =>
        {
            if (v != version && remember == null) return;
            List<Item> l = null;
            try { WithMusic(() => { l = f(); }); }
            catch (Exception) { if (silent) return; NotifyPanel(Lang.T("Could not load it", "No se pudo cargar")); }
            if (l != null && l.Count > 0 && remember != null) remember(l);
            BeginInvoke((Action)(() =>
            {
                if (v != version) return;
                rows = l ?? new List<Item>(); loading = false;
                if (onShown != null) onShown();
                Redraw();
            }));
        });
    }

    void PickItem(int i)
    {
        if (viewKind == "lyrics") // jump to that part of the song
        {
            var x = CurrentLyrics();
            if (x == null || !x.Synced || i >= x.T.Length || Json.Bool(state, "ad")) return;
            manualUntil = -10000;
            jobs.Add(() => { Music.Call("seek", x.T[i]); state = Music.Call("state"); sinceState.Restart(); });
            return;
        }
        var l = rows;
        if (l == null || i < 0 || i >= l.Count) return;
        var it = l[i];
        if (viewKind == "pick") AddTo(it);
        else if (viewKind == "playlists") OpenList(it);
        else if (viewKind == "queue")
        {
            pending = it; pendingUntil = uptime.ElapsedMilliseconds + 9000; pickedIndex = i;
            jobs.Add(() => Music.Call("jumpTo", i, it.Id));
            Redraw();
        }
        else PlayItem(it, text == "" && openedList != null ? openedList.Id : null); // continue with the rest of the playlist
    }

    // ---------- Editing the queue ----------

    void DragRowTo(int y)
    {
        dragY = y;
        if (!movingRow)
        {
            if (Math.Abs(y - pressedY) < E(5)) return;
            movingRow = true; activeRow = -1; rowShift = new float[pressedList.Count];
        }
        Redraw();
    }

    // Top of the dragged row, in the coordinates of the list.
    float DraggedTop()
    {
        float y = pressedRow * E(RowHeight) + dragY - pressedY + dragScroll;
        return Math.Max(0, Math.Min((pressedList.Count - 1) * E(RowHeight), y));
    }

    bool FollowDrag(float dt)
    {
        if (rows != pressedList || !panel || !Capture) { CancelDrag(); return true; }
        if (!movingRow) { pressedScroll = scroll.X; dragScroll = 0; return false; }
        var a = ListArea; int hf = E(RowHeight), edge = E(26);
        float speed = dragY < a.Y + edge ? dragY - a.Y - edge : dragY > a.Bottom - edge ? dragY - a.Bottom + edge : 0;
        if (speed != 0) ScrollTo(scrollTarget + Math.Max(-edge * 2, Math.Min(edge * 2, speed)) * 8 * dt);
        dragScroll = scroll.X - pressedScroll;
        dropRow = Math.Max(0, Math.Min(pressedList.Count - 1, (int)Math.Round(DraggedTop() / hf)));
        bool moving = speed != 0;
        for (int i = 0; i < rowShift.Length; i++)
        {
            float to = i > pressedRow && i <= dropRow ? -hf : i < pressedRow && i >= dropRow ? hf : 0;
            if (rowShift[i] == to) continue;
            rowShift[i] += (to - rowShift[i]) * Math.Min(1, dt * 22);
            if (Math.Abs(to - rowShift[i]) < 0.5f) rowShift[i] = to;
            moving = true;
        }
        return moving;
    }

    void CancelDrag()
    {
        bool moved = movingRow;
        pressedRow = -1; movingRow = false; pressedList = null;
        if (moved && viewKind == "queue" && text == "") ShowQueue(true); // changes were not shown meanwhile
        Redraw();
    }

    void ReleaseRow()
    {
        if (pressedRow < 0) return;
        int from = pressedRow, to = dropRow; bool moved = movingRow, same = rows == pressedList;
        pressedRow = -1; movingRow = false; pressedList = null;
        if (!same) { Redraw(); return; }
        if (!moved) { PickItem(from); return; }
        activeRow = to;
        if (from == to) { ShowQueue(true); Redraw(); return; }
        var l = new List<Item>(rows); var it = l[from];
        l.RemoveAt(from); l.Insert(to, it);
        int now = (int)Json.Num(state, "index");
        EditQueue(l, now == from ? to : now > from && now <= to ? now - 1 : now < from && now >= to ? now + 1 : now, "move", from, to, it.Id);
    }

    void RemoveSong(int i)
    {
        var l = new List<Item>(rows); var it = l[i];
        l.RemoveAt(i);
        int now = (int)Json.Num(state, "index");
        EditQueue(l, i < now ? now - 1 : now, "remove", i, it.Id);
        if (activeRow >= l.Count) activeRow = -1;
        ScrollTo(scrollTarget);
    }

    // The list changes at once; the page confirms it right after.
    void EditQueue(List<Item> l, int now, string f, params object[] a)
    {
        rows = l;
        var s = state as Dictionary<string, object>;
        if (s != null) { s = new Dictionary<string, object>(s); s["index"] = now; s["queued"] = l.Count; state = s; }
        int mine = ++queueEdits;
        Redraw();
        jobs.Add(() =>
        {
            try { Music.Call(f, a); }
            catch (Exception e) { NotifyPanel(Program.RootMessage(e)); }
            if (mine == queueEdits) BeginInvoke((Action)(() => { if (viewKind == "queue" && text == "" && pressedRow < 0) ShowQueue(true); }));
        });
    }

    // Button on the right of the row: play the whole playlist, remove from the queue, or queue the song after the current one.
    void QuickAction(int i)
    {
        var l = rows;
        if (l == null || i < 0 || i >= l.Count) return;
        var it = l[i];
        if (viewKind == "queue") { RemoveSong(i); return; }
        if (viewKind != "playlists") { PlayAfter(it); return; }
        NotifyPanel(Lang.T("Playing ", "Reproduciendo ") + it.Title);
        jobs.Add(() => WithMusic(() =>
        {
            var p = Music.ToItems(Json.Get(Music.Call("playlistPage", it.Id, ""), "items"));
            if (p.Count == 0) { NotifyPanel(Lang.T("Empty playlist", "Playlist vacia")); return; }
            Music.Call("playSong", p[0].Id, it.Id);
        }));
    }
    // ---------- Radio and add to playlist ----------

    void Radio()
    {
        if (Json.Str(state, "id") == "") { NotifyPanel(Lang.T("Nothing playing", "Nada sonando")); return; }
        NotifyPanel(Lang.T("Building the radio...", "Armando la radio..."));
        jobs.Add(() =>
        {
            try { Music.Call("radio"); NotifyPanel(Lang.T("Radio ready", "Radio lista: sigue sonando")); }
            catch (Exception) { NotifyPanel(Lang.T("Could not build the radio", "No se pudo armar la radio")); }
        });
    }

    void OpenTargets()
    {
        string id = Json.Str(state, "id");
        if (id == "") { NotifyPanel(Lang.T("Nothing playing", "Nada sonando")); return; }
        if (!Visible) ToggleVisible();
        if (clickThrough) ToggleClickThrough();
        StopTyping();
        toAdd = new Item { Id = id, Title = Json.Str(state, "title") };
        text = ""; searchAt = -1; openedList = null; showSettings = creating = false; picking = panel = true;
        emptyMessage = Lang.T("Click here to sign in", "Haz clic aqu\u00ed para iniciar sesi\u00f3n");
        RequestList("pick", false, () =>
        {
            var l = new List<Item>();
            if (!CheckSession()) return l;
            l.Add(new Item { Id = "", Title = Lang.T("New playlist", "Nueva playlist"), Artist = Lang.T("Private, starts with this song", "Privada, empieza con esta canci\u00f3n"), Duration = "", ImageUrl = "" });
            l.AddRange(Music.Items("targets", id));
            return l;
        }, null);
        HoldOpen();
    }

    void BackFromTargets()
    {
        if (creating) { creating = false; text = ""; StopTyping(); Redraw(); return; }
        picking = false; ShowTab();
    }

    void AddTo(Item it)
    {
        var c = toAdd;
        if (it.Id == "") { creating = true; text = ""; StartTyping(); return; }
        if (it.Duration != "") { NotifyPanel(Lang.T("Already in ", "Ya estaba en ") + it.Title); return; }
        NotifyPanel(Lang.T("Adding...", "Agregando..."));
        jobs.Add(() =>
        {
            try
            {
                bool already = Convert.ToString(Music.Call("addTo", it.Id, c.Id)) == "already";
                it.Duration = "x"; myLists = null;
                NotifyPanel((already ? Lang.T("Already in ", "Ya estaba en ") : Lang.T("Added to ", "Agregada a ")) + it.Title);
            }
            catch (Exception) { NotifyPanel(Lang.T("Could not add it", "No se pudo agregar")); }
        });
    }

    void CreateList()
    {
        string n = text.Trim(); var c = toAdd;
        if (n == "") return;
        text = ""; creating = picking = false;
        StopTyping(); ShowTab();
        NotifyPanel(Lang.T("Creating...", "Creando..."));
        jobs.Add(() =>
        {
            try { Music.Call("createPlaylist", n, c.Id); myLists = null; NotifyPanel(Lang.T("Created: ", "Creada: ") + n); }
            catch (Exception) { NotifyPanel(Lang.T("Could not create it", "No se pudo crear")); }
        });
    }

    void NotifyPanel(string m) { panelNotice = m; panelNoticeUntil = uptime.ElapsedMilliseconds + 2500; Redraw(); }

    void PlayItem(Item it, string list = null)
    {
        pending = it; pendingUntil = uptime.ElapsedMilliseconds + 9000;
        jobs.Add(() => WithMusic(() => Music.Call("playSong", it.Id, list)));
        Redraw();
    }

    void PlayAfter(Item it)
    {
        if (Json.Num(state, "queued") == 0) { PlayItem(it); return; }
        NotifyPanel(Lang.T("Up next: ", "Sigue: ") + it.Title);
        jobs.Add(() => { try { Music.Call("playNext", it.Id); } catch (Exception) { NotifyPanel(Lang.T("Could not add it", "No se pudo agregar")); } });
    }

    // ---------- Music ----------

    // The card does not reopen the music on its own, only when the user asks for something.
    static void WithMusic(Action a) { Music.OnlyIfOpen = false; try { a(); } finally { Music.OnlyIfOpen = true; } }

    // The card keeps showing the song. Anything the user asks for goes through the worker, which wakes it up first.
    void Rest()
    {
        var s = Music.Call("snapshot");
        if (IsPlaying() || Json.Bool(Music.Call("state"), "playing")) return;
        resting = s;
        Music.Close();
    }

    void WakeUp()
    {
        var s = resting;
        notice = Lang.T("Opening...", "Abriendo..."); Redraw();
        try { WithMusic(() => { resting = null; Music.Call("restore", s); state = Music.Call("state"); }); }
        catch (Exception) { state = null; playingWanted = -1; throw; }
        finally { sinceState.Restart(); lastPlaying = uptime.ElapsedMilliseconds; }
        if (playingWanted >= 0) Interlocked.Exchange(ref playingUntil, uptime.ElapsedMilliseconds + 4000);
        notice = null;
    }

    const int WakeMessage = 0x8001;
    static readonly string[] WakeCommands = { "togglePause", "next", "previous" };

    // Passes a terminal command to an island whose browser is resting. False if there is none.
    public static bool WakeFor(string command)
    {
        var h = FindWindow(null, Title); IntPtr answer;
        return h != IntPtr.Zero && SendMessageTimeout(h, WakeMessage, new IntPtr(Array.IndexOf(WakeCommands, command)), IntPtr.Zero, 2, 2000, out answer) != IntPtr.Zero && answer == new IntPtr(1);
    }

    void WorkerLoop()
    {
        foreach (var t in jobs.GetConsumingEnumerable())
        {
            try { if (resting != null) WakeUp(); t(); } catch (Exception e) { notice = state == null ? Lang.T("Music is closed", "Musica cerrada") : e.Message; }
            Redraw();
        }
    }

    void PollLoop()
    {
        while (true)
        {
            Thread.Sleep(400);
            if (Lang.Reload() && IsHandleCreated) BeginInvoke((Action)ApplyLanguage); // changed from the terminal
            if (!Music.OnlyIfOpen) continue; // still opening
            if (resting != null)
            {
                if (BrowserHost.IsOpen() && Music.OnlyIfOpen) resting = null; // opened from the terminal
                else continue;
            }
            try
            {
                var e = Music.Call("state");
                if (panel && viewKind == "queue" && (Json.Str(e, "id") != Json.Str(state, "id") || Json.Num(e, "queued") != Json.Num(state, "queued")))
                    BeginInvoke((Action)(() => { if (viewKind == "queue" && text == "" && pressedRow < 0) ShowQueue(true); }));
                bool changes = Json.Str(e, "id") != Json.Str(state, "id") || Json.Bool(e, "playing") != Json.Bool(state, "playing") || Json.Num(e, "vol") != Json.Num(state, "vol");
                state = e; sinceState.Restart(); ConfirmPause();
                int now = Json.Bool(e, "signedIn") ? 1 : 0;
                if (session >= 0 && session != now) { ForgetAccount(); changes = true; }
                session = now;
                if (notice != null) { notice = null; changes = true; }
                if (Json.Bool(e, "playing") && !Json.Bool(e, "ad") && Json.Num(e, "t") > 0.5) Platform.HideWindow();
                if (!Json.Bool(e, "ad") && (lyricsInPill || panel && viewKind == "lyrics")) RequestLyrics(Json.Str(e, "id"));
                if (changes) Redraw();
                long t = uptime.ElapsedMilliseconds;
                if (IsPlaying() || pending != null || Platform.IsTerminalOpen()) lastPlaying = t;
                if (restWhenPaused && t - Math.Max(lastPlaying, lastMove) > RestAfter) { lastPlaying = t; jobs.Add(Rest); }
            }
            catch { if (resting != null) continue; if (state != null) { ForgetAccount(); session = -1; } state = null; playingWanted = -1; notice = Lang.T("Music is closed", "Musica cerrada"); Redraw(); Thread.Sleep(1000); }
        }
    }

    // Returns the album art if cached; otherwise downloads it in the background and redraws when it arrives.
    CoverArt GetCover(string url)
    {
        if (string.IsNullOrEmpty(url)) return null;
        CoverArt a;
        if (artCache.TryGetValue(url, out a)) return a;
        if (artCache.Count > 250) artCache.Clear();
        float k = scale;
        if (!artCache.TryAdd(url, null)) return null;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u) || u.Scheme != "https" ||
                !Array.Exists(Provider.Current.ImageHosts, h => u.Host.EndsWith(h))) return;
            try
            {
                using (var w = new WebClient { Proxy = null })
                using (var ms = new MemoryStream(w.DownloadData(u)))
                using (var img = Image.FromStream(ms))
                {
                    var g = SquareCover(img, (int)Math.Round(50 * (double)k), 9 * k);
                    var finished = new CoverArt { Large = g, Small = SquareCover(img, (int)Math.Round(34 * (double)k), 7 * k), Accent = VividColor(g) };
                    if (k == scale) artCache[url] = finished; else { CoverArt x; artCache.TryRemove(url, out x); } // the size changed meanwhile
                }
                Redraw();
            }
            catch { } // without album art, a music note is drawn
        });
        return null;
    }

    // Pixel by pixel copy, no resampling.
    internal static void CopyPixels(Graphics g, Bitmap b, int x, int y)
    {
        var im = g.InterpolationMode; var po = g.PixelOffsetMode;
        g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(b, new Rectangle(x, y, b.Width, b.Height), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel);
        g.InterpolationMode = im; g.PixelOffsetMode = po;
    }

    // Downscales by averaging each block of pixels: clean edges, no halos.
    internal static Bitmap Downscale(Bitmap b, int n)
    {
        int k = b.Width / n, w = b.Width;
        var r = new Bitmap(n, n, PixelFormat.Format32bppPArgb);
        var d = b.LockBits(new Rectangle(0, 0, w, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        var o = new byte[d.Stride * b.Height]; Marshal.Copy(d.Scan0, o, 0, o.Length); int step = d.Stride; b.UnlockBits(d);
        var e = r.LockBits(new Rectangle(0, 0, n, n), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        var s = new byte[e.Stride * n];
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) for (int c = 0; c < 4; c++)
        {
            int sum = 0;
            for (int j = 0; j < k; j++) for (int i = 0; i < k; i++) sum += o[(y * k + j) * step + (x * k + i) * 4 + c];
            s[y * e.Stride + x * 4 + c] = (byte)((sum + k * k / 2) / (k * k));
        }
        Marshal.Copy(s, 0, e.Scan0, s.Length); r.UnlockBits(e);
        return r;
    }

    static Bitmap SquareCover(Image img, int n, float radius)
    {
        int side = Math.Min(img.Width, img.Height), m = n * 4;
        using (var frame = new Bitmap(m, m, PixelFormat.Format32bppPArgb)) using (var b = new Bitmap(m, m, PixelFormat.Format32bppPArgb))
        {
            using (var g = Graphics.FromImage(frame)) using (var at = new ImageAttributes())
            {
                at.SetWrapMode(WrapMode.TileFlipXY);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(img, new Rectangle(0, 0, m, m), (img.Width - side) / 2, (img.Height - side) / 2, side, side, GraphicsUnit.Pixel, at);
            }
            using (var g = Graphics.FromImage(b)) using (var t = new TextureBrush(frame)) using (var p = RoundedRect(new RectangleF(0, 0, m, m), radius * 4))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.FillPath(t, p);
            }
            return Downscale(b, n);
        }
    }

    // Most vivid color of the album art, lightened to read well on a dark background.
    static Color VividColor(Bitmap b)
    {
        double r = 0, g = 0, a = 0, total = 0;
        for (int y = 0; y < b.Height; y += 3)
            for (int x = 0; x < b.Width; x += 3)
            {
                var c = b.GetPixel(x, y);
                double weight = Math.Pow(c.GetSaturation() * (1 - Math.Abs(c.GetBrightness() - 0.5) * 2), 2);
                r += c.R * weight; g += c.G * weight; a += c.B * weight; total += weight;
            }
        if (total < 4) return Color.Empty; // black and white album art
        r /= total; g /= total; a /= total;
        double f = 230 / Math.Max(1, Math.Max(r, Math.Max(g, a)));
        return Color.FromArgb((int)Math.Min(255, r * f), (int)Math.Min(255, g * f), (int)Math.Min(255, a * f));
    }

    void SendCommand(string f) { jobs.Add(() => Music.Call(f)); }

    void SkipTrack(string f)
    {
        playingWanted = -1;
        jobs.Add(() => { Music.Call(f); Thread.Sleep(120); state = Music.Call("state"); sinceState.Restart(); });
    }

    bool IsPlaying() { int l = playingWanted; return l >= 0 ? l == 1 : Json.Bool(state, "playing"); }

    void TogglePause()
    {
        // If the music was closed from the console, the play button opens it again.
        if (state == null) { notice = Lang.T("Opening...", "Abriendo..."); jobs.Add(() => WithMusic(() => { state = Music.Call("state"); notice = null; })); Redraw(); return; }
        if (fadeState == 1) fadeState = 3;
        playingWanted = IsPlaying() ? 0 : 1;
        Interlocked.Exchange(ref playingUntil, uptime.ElapsedMilliseconds + 4000);
        Redraw();
        // In a burst of clicks only the last one counts: it sends the wanted state, not a toggle.
        if (Interlocked.Exchange(ref pausePending, 1) == 1) return;
        jobs.Add(() =>
        {
            Interlocked.Exchange(ref pausePending, 0);
            int x = playingWanted;
            if (x < 0) return;
            try { Music.Call("setPlaying", x == 1); Thread.Sleep(100); state = Music.Call("state"); sinceState.Restart(); }
            catch { playingWanted = -1; throw; }
            ConfirmPause();
        });
    }

    void ConfirmPause()
    {
        int x = playingWanted;
        if (x >= 0 && pausePending == 0 && (Json.Bool(state, "playing") == (x == 1) || uptime.ElapsedMilliseconds > Interlocked.Read(ref playingUntil))) { playingWanted = -1; Redraw(); }
    }

    double CurrentTime() { return Math.Min(Json.Num(state, "d"), Json.Num(state, "t") + (Json.Bool(state, "playing") ? sinceState.Elapsed.TotalSeconds : 0)); }

    void SeekTo(int x)
    {
        if (Json.Bool(state, "ad")) return;
        Interlocked.Exchange(ref seekTarget, Json.Num(state, "d") * (x - timeBar.X) / timeBar.Width);
        if (Interlocked.Exchange(ref seekPending, 1) == 1) return;
        jobs.Add(() => { Interlocked.Exchange(ref seekPending, 0); Music.Call("seek", Interlocked.CompareExchange(ref seekTarget, 0, -1)); state = Music.Call("state"); sinceState.Restart(); });
    }

    int Vol() { int v = volumeTarget; return v >= 0 ? v : (int)Json.Num(state, "vol"); }
    void Volume(int d) { volumeFlash = uptime.ElapsedMilliseconds; if (fadeState == 1) { fadeState = 3; return; } SetVolume(Vol() + d); }
    void VolumeAt(int x) { SetVolume((int)Math.Round((x - volumeBar.X) * 100.0 / volumeBar.Width)); }
    void ToggleMute() { if (Vol() > 0) { volumeBefore = Vol(); SetVolume(0); } else SetVolume(volumeBefore); }

    void SetVolume(int v)
    {
        if (state == null) return;
        if (fadeState == 1) fadeState = 2;
        volumeTarget = Math.Max(0, Math.Min(100, v));
        Redraw();
        // Dragging produces many changes: only the last one is sent.
        if (Interlocked.Exchange(ref volumePending, 1) == 1) return;
        jobs.Add(() =>
        {
            Interlocked.Exchange(ref volumePending, 0);
            int x = volumeTarget;
            if (x < 0) return;
            try
            {
                Music.Call("volume", x);
                File.WriteAllText(Music.VolumeFile, x.ToString());
                state = Music.Call("state"); sinceState.Restart();
            }
            finally { if (volumeTarget == x) volumeTarget = -1; }
        });
    }

    // ---------- Drawing ----------

    // The canvas lives in Windows memory and is reused: nothing is copied each frame.
    Bitmap canvas, pillLayer, cardLayer;
    IntPtr canvasDc, canvasBitmap;

    void PrepareCanvas()
    {
        if (canvas != null) return;
        var bi = new BitmapInfo { StructSize = 40, BitmapWidth = Width, BitmapHeight = -Height, Planes = 1, Bits = 32 };
        IntPtr bits, screen = GetDC(IntPtr.Zero);
        canvasDc = CreateCompatibleDC(screen);
        canvasBitmap = CreateDIBSection(screen, ref bi, 0, out bits, IntPtr.Zero, 0);
        SelectObject(canvasDc, canvasBitmap);
        ReleaseDC(IntPtr.Zero, screen);
        canvas = new Bitmap(Width, Height, Width * 4, PixelFormat.Format32bppPArgb, bits);
        pillLayer = new Bitmap(E(MaxPillWidth), E(PillHeight), PixelFormat.Format32bppPArgb);
        cardLayer = new Bitmap(E(CardWidth), E(CardHeight), PixelFormat.Format32bppPArgb);
    }

    void FreeCanvas()
    {
        if (canvas == null) return;
        canvas.Dispose(); pillLayer.Dispose(); cardLayer.Dispose(); canvas = null;
        DeleteDC(canvasDc); DeleteObject(canvasBitmap);
    }

    void PaintCanvas()
    {
        if (!IsHandleCreated) return;
        PrepareCanvas();
        var i = IslandBounds(); float a = reveal.X;
        using (var g = Graphics.FromImage(canvas))
        {
            SetQuality(g);
            g.Clear(Color.Transparent);
            float radius = Math.Min(i.Height / 2f, (14 + 4 * a) * scale);
            for (int s = 4; s >= 1; s--) // soft shadow
            {
                var r = RectangleF.Inflate(i, s * scale, s * scale); r.Offset(0, 1.5f * scale);
                using (var p = RoundedRect(r, radius + s * scale)) using (var b = new SolidBrush(Color.FromArgb(16, 0, 0, 0))) g.FillPath(b, p);
            }
            using (var p = RoundedRect(i, radius))
            {
                using (var b = new SolidBrush(Backdrop)) g.FillPath(b, p);
            }
            using (var p = RoundedRect(RectangleF.Inflate(i, -0.5f, -0.5f), radius - 0.5f))
            using (var pen = new Pen(Color.FromArgb(clickThrough ? 90 : 34, Foreground), 1)) g.DrawPath(pen, p);
            int x0 = X0, y0 = Y0, col = position % 3, pw = (int)Math.Round(pillWidthSpring.X * scale);
            var noClip = g.Save();
            using (var inside = RoundedRect(RectangleF.Inflate(i, -scale, -scale), radius - scale)) g.SetClip(inside);
            DrawLayer(g, pillLayer, col == 0 ? x0 : col == 1 ? (Width - pw) / 2 : x0 + cardLayer.Width - pw, AtBottom ? Height - E(Gutter) - pillLayer.Height : y0, 1 - a * 3.5f, DrawPill);
            DrawLayer(g, cardLayer, x0, y0, (a - 0.4f) / 0.6f, DrawCard);
            g.Restore(noClip);
            if (unfold.X > 0.01f && a > 0.6f)
            {
                var before = g.Save();
                g.SetClip(new RectangleF(i.X + scale, AtBottom ? i.Y + 8 * scale : y0 + E(CardHeight), i.Width - 2 * scale, Math.Max(0, i.Height - E(CardHeight) - 8 * scale)));
                g.TranslateTransform(x0, y0 - PanelLift);
                if (showSettings) DrawSettings(g); else DrawPanel(g);
                g.Restore(before);
            }
        }
        var dim = new Size(Width, Height); var origin = Point.Empty; var pos = new Point((int)Math.Round(winX.X), (int)Math.Round(winY.X));
        var blend = new BlendFunction { Alpha = (byte)Math.Round(opacity * 2.55 * Math.Max(0, Math.Min(1, presence.X))), Format = 1 };
        UpdateLayeredWindow(Handle, IntPtr.Zero, ref pos, ref dim, canvasDc, ref origin, 0, ref blend, 2);
    }

    // Draws directly when opaque; otherwise uses a layer to blend the pill and the card.
    void DrawLayer(Graphics g, Bitmap layer, int x, int y, float alpha, Action<Graphics> draw)
    {
        if (alpha <= 0.01f) return;
        if (alpha >= 1) { var before = g.Save(); g.TranslateTransform(x, y); draw(g); g.Restore(before); return; }
        using (var gc = Graphics.FromImage(layer)) { SetQuality(gc); gc.Clear(Backdrop); draw(gc); }
        using (var at = new ImageAttributes())
        {
            at.SetColorMatrix(new ColorMatrix { Matrix33 = alpha });
            g.DrawImage(layer, new Rectangle(x, y, layer.Width, layer.Height), 0, 0, layer.Width, layer.Height, GraphicsUnit.Pixel, at);
        }
    }

    static void SetQuality(Graphics g) { g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; }

    string TitleText()
    {
        var s = state; var pr = pending;
        if (pr != null) return pr.Title;
        return notice ?? (Json.Str(s, "id") == "" ? Lang.T("Nothing playing", "Nada sonando") : Json.Bool(s, "ad") ? Lang.T("Ad", "Anuncio") : Json.Str(s, "title"));
    }

    CoverArt CurrentArt() { var p = pending; return GetCover(p != null ? p.ImageUrl : Json.Str(state, "img")); }

    void DrawPill(Graphics g)
    {
        int w = (int)Math.Round(targetWidth * scale), h = E(PillHeight);
        if (uptime.ElapsedMilliseconds - volumeFlash < 1500) // when the volume changes through shortcuts
        {
            Icons.Volume(g, new RectangleF(E(9), h / 2f - E(9), E(18), E(18)), Foreground, Vol());
            DrawBar(g, new RectangleF(E(34), h / 2f - 1.5f * scale, E(124), 3 * scale), Vol() / 100.0, Foreground);
            DrawText(g, Vol().ToString(), fPill, Foreground, new Rectangle(E(160), 0, E(28), h), StringAlignment.Far);
            return;
        }
        var art = CurrentArt();
        DrawWaves(g, 13 * scale, h / 2f, AccentFor(art));
        if (pillWidthSpring.X < MinPillWidth + 6) return; // only the wave bars
        int k = (int)Math.Min(255, 60 + (uptime.ElapsedMilliseconds - lineChangedAt) * 195 / 160);
        var before = g.Save(); g.SetClip(new Rectangle(0, 0, (int)(pillWidthSpring.X * scale) - E(8), h), CombineMode.Intersect);
        DrawText(g, (panel ? null : panelNotice) ?? pillLine ?? TitleText(), fPill, Color.FromArgb(k, Foreground), new Rectangle(E(34), 0, Math.Max(E(20), w - E(44)), h), StringAlignment.Near);
        g.Restore(before);
    }

    // Bars that move while playing and rest when paused.
    void DrawWaves(Graphics g, float x, float cy, Color c)
    {
        bool playing = IsPlaying();
        double t = uptime.Elapsed.TotalSeconds;
        using (var b = new SolidBrush(playing ? c : Muted))
            for (int i = 0; i < 3; i++)
            {
                double n = playing ? 0.35 + 0.65 * Math.Abs(Math.Sin(t * (3.0 + i * 0.8) + i * 1.9)) : 0.25;
                float tall = (float)(12 * n * scale);
                using (var p = RoundedRect(new RectangleF((float)Math.Round(x + i * 5 * scale), cy - tall / 2, (float)Math.Round(3 * scale), tall), 1.5f * scale)) g.FillPath(b, p);
            }
    }

    void DrawCover(Graphics g, Rectangle r, Bitmap b, float radius)
    {
        if (b != null) { CopyPixels(g, b, r.X, r.Y); return; }
        using (var p = RoundedRect(r, radius))
            {
                using (var s = new SolidBrush(FieldColor)) g.FillPath(s, p);
                float n = r.Width * 0.44f; Icons.MusicNote(g, new RectangleF(r.X + (r.Width - n) / 2, r.Y + (r.Height - n) / 2, n, n), Muted);
            }
    }

    void DrawCard(Graphics g)
    {
        var s = state; var pr = pending; var art = CurrentArt(); var accent = AccentFor(art);
        DrawCover(g, R(12, 9, 50, 50), art == null ? null : art.Large, 9 * scale);
        string sub = !panel && panelNotice != null ? panelNotice : pr != null ? pr.Artist : notice == Lang.T("Music is closed", "Musica cerrada") ? Lang.T("Press play to open it", "Pulsa play para abrirla") : notice != null ? (accountBusy != null && s == null ? Lang.T("Then close the window", "Luego cierra la ventana") : "") : Json.Str(s, "id") == "" ? Lang.T("Search with the magnifier", "Busca algo con la lupa") : Json.Str(s, "artist");
        DrawText(g, TitleText(), fTitle, Foreground, R(74, 14, 160, 20), StringAlignment.Near);
        int taken = 0;
        if (timerText != "")
        {
            taken = (int)Math.Ceiling(MeasureText(g, timerText)) + E(16);
            Icons.Moon(g, new RectangleF(E(234) - taken, E(36), E(13), E(13)), accent);
            DrawText(g, timerText, fBody, accent, new Rectangle(E(236) - taken + E(13), E(34), taken, E(18)), StringAlignment.Near);
            taken += E(8);
        }
        DrawText(g, sub, fBody, Muted, new Rectangle(E(74), E(34), E(160) - taken, E(18)), StringAlignment.Near);

        for (int i = 0; i < buttons.Length; i++)
            if (i != Play && glow[i].X > 0.01f)
                using (var b = new SolidBrush(Color.FromArgb((int)(28 * Math.Min(1, glow[i].X)), Foreground))) using (var p = RoundedRect(buttons[i], 8 * scale)) g.FillPath(b, p);
        Icons.JumpTo(g, CenterIn(buttons[PreviousTrack], 20), Foreground, true);
        Icons.JumpTo(g, CenterIn(buttons[NextTrack], 20), Foreground, false);
        int grow = (int)Math.Round(glow[Play].X * 1.4f * scale);
        Icons.Disc(g, Rectangle.Inflate(buttons[Play], grow, grow), Foreground);
        if (IsPlaying() || pr != null) Icons.PauseIcon(g, CenterIn(buttons[Play], 20), TargetBackdrop); else Icons.PlayIcon(g, CenterIn(buttons[Play], 20), TargetBackdrop);
        Icons.Volume(g, CenterIn(buttons[MuteButton], 20), Muted, Vol());
        DrawBar(g, new RectangleF(volumeBar.X, volumeBar.Y + volumeBar.Height / 2f - 1.5f * scale, volumeBar.Width, 3 * scale), Vol() / 100.0, Foreground);
        float vx = volumeBar.X + volumeBar.Width * Vol() / 100f, vy = volumeBar.Y + volumeBar.Height / 2f;
        Icons.Disc(g, new RectangleF(vx - 5 * scale, vy - 5 * scale, 10 * scale, 10 * scale), Foreground);
        Icons.Magnifier(g, CenterIn(buttons[Magnifier], 20), panel ? accent : Muted);
        Icons.Pin(g, CenterIn(buttons[Pin], 20), Pinned ? accent : Muted, Pinned);

        double d = Json.Num(s, "d");
        DrawBar(g, new RectangleF(timeBar.X, timeBar.Y + timeBar.Height / 2f - 1.25f * scale, timeBar.Width, 2.5f * scale), d > 0 && pr == null ? CurrentTime() / d : 0, accent);
    }

    RectangleF CenterIn(Rectangle r, float n) { n *= scale; return new RectangleF(r.X + (r.Width - n) / 2f, r.Y + (r.Height - n) / 2f, n, n); }

    void DrawPanel(Graphics g)
    {
        using (var p = RoundedRect(field, 10 * scale))
        {
            using (var b = new SolidBrush(FieldColor)) g.FillPath(b, p);
            if (typing) using (var pen = new Pen(Color.FromArgb(90, Foreground), Math.Max(1, scale))) g.DrawPath(pen, p);
        }
        var ri = new RectangleF(field.X + E(10), field.Y + E(9), E(16), E(16));
        if (creating) Icons.Plus(g, ri, Muted); else Icons.Magnifier(g, ri, Muted);
        var rt = new Rectangle(field.X + E(34), field.Y, field.Width - E(72), field.Height);
        if (text == "" && !typing) DrawText(g, Lang.T("Search songs or artists", "Buscar canciones o artistas"), fBody, Muted, rt, StringAlignment.Near);
        else
        {
            if (creating && text == "") DrawText(g, Lang.T("  Name of the new playlist", "  Nombre de la playlist nueva"), fBody, Muted, rt, StringAlignment.Near);
            string v = text; float wide;
            while ((wide = MeasureText(g, v)) > rt.Width - E(4) && v.Length > 1) v = v.Substring(1); // the end is always visible
            DrawText(g, v, fBody, Foreground, new Rectangle(rt.X, rt.Y, rt.Width + E(10), rt.Height), StringAlignment.Near);
            if (typing && uptime.ElapsedMilliseconds / 530 % 2 == 0) using (var b = new SolidBrush(Foreground)) g.FillRectangle(b, (float)Math.Round(rt.X + wide + scale), rt.Y + E(9), Math.Max(1, 1.4f * scale), rt.Height - E(18));
        }
        if (text != "") Icons.Cross(g, new RectangleF(field.Right - E(25), field.Y + E(10), E(14), E(14)), Muted);

        DrawHeader(g);

        var area = ListArea; var l = rows; int hf = E(RowHeight);
        g.SetClip(area, CombineMode.Intersect);
        if (viewKind == "lyrics") { DrawLyrics(g, area); return; }
        if (loading || l == null)
        {
            int pulse = 20 + (int)(10 * Math.Sin(uptime.Elapsed.TotalSeconds * 5));
            using (var b = new SolidBrush(Color.FromArgb(pulse, Foreground)))
                for (int i = 0; i < 6; i++)
                {
                    int y = area.Y + i * hf;
                    using (var p = RoundedRect(new Rectangle(area.X + E(6), y + E(6), E(34), E(34)), 7 * scale)) g.FillPath(b, p);
                    using (var p = RoundedRect(new Rectangle(area.X + E(52), y + E(11), E(190 - i * 13), E(9)), 4 * scale)) g.FillPath(b, p);
                    using (var p = RoundedRect(new Rectangle(area.X + E(52), y + E(27), E(110 + i * 7), E(7)), 3 * scale)) g.FillPath(b, p);
                }
            return;
        }
        if (l.Count == 0) { DrawText(g, emptyMessage, fBody, OffersSignIn ? Foreground : Muted, new Rectangle(area.X, area.Y, area.Width, E(80)), StringAlignment.Center); return; }
        int nowIndex = pending != null ? pickedIndex : (int)Json.Num(state, "index");
        string id = pending != null ? pending.Id : Json.Str(state, "id");
        for (int i = Math.Max(0, (int)(scroll.X / hf) - (movingRow ? 1 : 0)); i < l.Count; i++)
        {
            float y = area.Y + i * hf - scroll.X;
            if (y > area.Bottom + hf) break; // one more than fits: it may be moving up
            if (movingRow && i < rowShift.Length) y += rowShift[i];
            if (movingRow && i == pressedRow) continue; // drawn last, above the others
            DrawRow(g, area, l, i, y, nowIndex, id);
        }
        if (movingRow && pressedRow < l.Count && l == pressedList)
        {
            float y = area.Y + DraggedTop() - scroll.X;
            using (var b = new SolidBrush(ChipColor)) using (var p = RoundedRect(new RectangleF(area.X, y + 1, area.Width, hf - 2), 9 * scale)) g.FillPath(b, p);
            DrawRow(g, area, l, pressedRow, y, nowIndex, id);
        }
        DrawScrollBar(g, area, l.Count * hf);
    }

    void DrawRow(Graphics g, Rectangle area, List<Item> l, int i, float y, int nowIndex, string id)
    {
        int hf = E(RowHeight);
        var it = l[i]; bool isPlaying = viewKind == "queue" ? i == nowIndex : it.Id == id, hovered = i == activeRow;
        int rowY = (int)Math.Round(y);
        if (hovered) using (var b = new SolidBrush(Color.FromArgb(20, Foreground))) using (var p = RoundedRect(new Rectangle(area.X, rowY + 1, area.Width, hf - 2), 9 * scale)) g.FillPath(b, p);
        var art = GetCover(it.ImageUrl);
        var rp = new Rectangle(area.X + E(6), rowY + E(6), E(34), E(34));
        if (viewKind == "pick" && it.Id == "")
        {
            using (var b = new SolidBrush(FieldColor)) using (var p = RoundedRect(rp, 7 * scale)) g.FillPath(b, p);
            Icons.Plus(g, CenterIn(rp, 16), Foreground);
        }
        else DrawCover(g, rp, art == null ? null : art.Small, 7 * scale);
        DrawText(g, it.Title, fTitle, isPlaying ? AccentFor(art) : Foreground, new Rectangle(area.X + E(52), rowY + E(5), area.Width - E(112), E(20)), StringAlignment.Near);
        DrawText(g, it.Artist, fBody, Muted, new Rectangle(area.X + E(52), rowY + E(23), area.Width - E(112), E(17)), StringAlignment.Near);
        if (viewKind == "pick") { if (it.Duration != "") Icons.CheckMark(g, new RectangleF(area.Right - E(30), rowY + E(14), E(18), E(18)), Foreground); }
        else if (hovered && viewKind == "playlists") Icons.PlayIcon(g, new RectangleF(area.Right - E(30), rowY + E(14), E(18), E(18)), hoveredMore ? Foreground : Muted);
        else if (hovered && viewKind == "queue") Icons.Cross(g, new RectangleF(area.Right - E(28), rowY + E(16), E(14), E(14)), hoveredMore ? Foreground : Muted);
        else if (hovered) Icons.Plus(g, new RectangleF(area.Right - E(29), rowY + E(15), E(16), E(16)), hoveredMore ? Foreground : Muted);
        else DrawText(g, it.Duration, fBody, Muted, new Rectangle(area.Right - E(58), rowY, E(48), hf), StringAlignment.Far);
    }

    void DrawScrollBar(Graphics g, Rectangle area, float total)
    {
        if (total > area.Height)
        {
            float tall = Math.Max(E(24), area.Height * area.Height / total), y = area.Y + (area.Height - tall) * scroll.X / (total - area.Height);
            using (var b = new SolidBrush(Faint)) using (var p = RoundedRect(new RectangleF(area.Right + 2 * scale, y, 3 * scale, tall), 1.5f * scale)) { g.ResetClip(); g.SetClip(new Rectangle(area.X, area.Y, area.Width + E(8), area.Height)); g.FillPath(b, p); }
        }
    }

    void DrawHeader(Graphics g)
    {
        var z0 = tabAreas[0]; int endAt = gearArea.X - E(6);
        Icons.Gear(g, CenterIn(gearArea, 18), hoveredSetting == 20 ? Foreground : Muted);
        bool hasNotice = panelNotice != null && uptime.ElapsedMilliseconds < panelNoticeUntil;
        var l = rows; string rightText = hasNotice ? panelNotice : !loading && l != null && l.Count > 0 && viewKind != "playlists" && viewKind != "pick" ? l.Count + Lang.T(" songs", " canciones") : "";
        var lyr = viewKind == "lyrics" ? CurrentLyrics() : null;
        if (!hasNotice && lyr != null && lyr.X.Length > 0) rightText = (lyr.Synced ? "" : Lang.T("Not synced \u00b7 ", "Sin sincronizar \u00b7 ")) + lyr.Source;
        int freeWidth = tabAreas[3].Right + E(12);
        if (picking)
        {
            freeWidth = E(210);
            Icons.BackArrow(g, new RectangleF(E(12), z0.Y + E(4), E(16), E(16)), hoveredTab == 0 ? Foreground : Muted);
            DrawText(g, creating ? Lang.T("New playlist", "Nueva playlist") : Lang.T("Add to playlist", "Agregar a playlist"), fSmall, Foreground, new Rectangle(E(32), z0.Y, freeWidth - E(44), z0.Height), StringAlignment.Near);
            if (!hasNotice) rightText = creating ? Lang.T("Enter to create it", "Enter para crearla") : toAdd.Title;
        }
        else if (text != "") { DrawText(g, Lang.T("Results", "Resultados"), fSmall, Muted, new Rectangle(E(16), z0.Y, E(200), z0.Height), StringAlignment.Near); }
        else if (openedList != null)
        {
            freeWidth = E(330);
            var c = hoveredTab == 0 ? Foreground : Muted;
            Icons.BackArrow(g, new RectangleF(E(12), z0.Y + E(4), E(16), E(16)), c);
            DrawText(g, openedList.Title, fSmall, Foreground, new Rectangle(E(32), z0.Y, freeWidth - E(44), z0.Height), StringAlignment.Near);
        }
        else
        {
            using (var b = new SolidBrush(ChipColor)) using (var p = RoundedRect(new RectangleF(markX.X, z0.Y, markW.X, z0.Height), z0.Height / 2f)) g.FillPath(b, p);
            for (int i = 0; i < tabAreas.Length; i++) DrawText(g, TabNames[i], fSmall, i == activeTab || i == hoveredTab ? Foreground : Muted, tabAreas[i], StringAlignment.Center);
        }
        DrawText(g, rightText, fSmall, hasNotice ? Foreground : Muted, new Rectangle(freeWidth, z0.Y, endAt - freeWidth, z0.Height), StringAlignment.Far);
    }

    float MeasureText(Graphics g, string t)
    {
        using (var f = new StringFormat(StringFormat.GenericTypographic)) { f.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces; return g.MeasureString(t, fBody, 9999, f).Width; }
    }

    static void DrawBar(Graphics g, RectangleF r, double v, Color c)
    {
        r = new RectangleF((float)Math.Round(r.X), (float)Math.Round(r.Y), (float)Math.Round(r.Width), Math.Max(3, (float)Math.Round(r.Height)));
        using (var p = RoundedRect(r, r.Height / 2)) using (var b = new SolidBrush(Faint)) g.FillPath(b, p);
        float w = (float)(r.Width * Math.Max(0, Math.Min(1, v)));
        if (w >= r.Height) using (var p = RoundedRect(new RectangleF(r.X, r.Y, w, r.Height), r.Height / 2)) using (var b = new SolidBrush(c)) g.FillPath(b, p);
    }

    static void DrawText(Graphics g, string t, Font f, Color c, Rectangle r, StringAlignment a)
    {
        using (var b = new SolidBrush(c))
        using (var s = new StringFormat(StringFormat.GenericTypographic) { Alignment = a, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
        {
            s.FormatFlags |= StringFormatFlags.NoWrap;
            g.DrawString(t, f, b, r, s);
        }
    }

    internal static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath(); float d = Math.Max(0.5f, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }

    static Icon AppIcon()
    {
        using (var b = new Bitmap(32, 32))
        {
            using (var g = Graphics.FromImage(b)) using (var r = new SolidBrush(Brand))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillEllipse(r, 1, 1, 30, 30);
                Icons.PlayIcon(g, new RectangleF(7, 7, 18, 18), Color.White);
            }
            return Icon.FromHandle(b.GetHicon());
        }
    }

    // Flat menu that matches the card.
    class FlatRenderer : ToolStripProfessionalRenderer
    {
        static Color F { get { return Mix(TargetBackdrop, Foreground, 0.02f); } }
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { e.Graphics.Clear(F); }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e) { using (var p = new Pen(ChipColor)) e.Graphics.DrawLine(p, 10, e.Item.Height / 2, e.Item.Width - 10, e.Item.Height / 2); }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(ChipColor)) using (var p = RoundedRect(new RectangleF(4, 1, e.Item.Width - 8, e.Item.Height - 2), 6)) e.Graphics.FillPath(b, p);
        }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var r = e.ImageRectangle; Icons.CheckMark(e.Graphics, new RectangleF(r.X, r.Y, r.Width, r.Height), Foreground);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = Muted; base.OnRenderArrow(e); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BlendFunction { public byte Operation, Flags, Alpha, Format; }
    [StructLayout(LayoutKind.Sequential)] struct BitmapInfo { public int StructSize, BitmapWidth, BitmapHeight; public short Planes, Bits; public int Comp, ImageSize, X, Y, ColorsUsed, Important, Color; }
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, int m, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr result);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref Point pos, ref Size dim, IntPtr src, ref Point origin, int key, ref BlendFunction m, int flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo bi, uint usage, out IntPtr bits, IntPtr sec, uint off);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int s);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, int[] r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ToUnicodeEx(uint vk, uint sc, byte[] e, System.Text.StringBuilder b, int n, uint f, IntPtr d);
    [DllImport("user32.dll")] static extern uint MapVirtualKeyEx(uint c, uint t, IntPtr d);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int n);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string windowClass, string title);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, int mod, int vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr z, int x, int y, int w, int a, uint f);
}

// Custom icons on a 24x24 grid, all with the same stroke and round caps.
static class Icons
{
    public delegate void IconPainter(Graphics g, RectangleF r, Color c);
    const float StrokeWidth = 1.9f;

    static readonly System.Collections.Generic.Dictionary<string, Bitmap> iconCache = new System.Collections.Generic.Dictionary<string, Bitmap>();

    // GDI+ antialiasing is rough on strokes this small: draw 8 times larger and downscale.
    static void DrawIcon(Graphics g, RectangleF r, Color c, Action<Graphics, Pen, Brush> draw, int variant = 0, [CallerMemberName] string name = null)
    {
        int n = Math.Max(1, (int)Math.Round(r.Width));
        var key = name + variant + "/" + n + "/" + c.ToArgb();
        Bitmap b;
        if (!iconCache.TryGetValue(key, out b))
        {
            if (iconCache.Count > 400) iconCache.Clear();
            using (var bigBitmap = new Bitmap(n * 8, n * 8, PixelFormat.Format32bppPArgb))
            {
                using (var gg = Graphics.FromImage(bigBitmap))
                using (var p = new Pen(c, StrokeWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                using (var s = new SolidBrush(c))
                {
                    gg.SmoothingMode = SmoothingMode.AntiAlias; gg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    gg.ScaleTransform(n * 8 / 24f, n * 8 / 24f);
                    draw(gg, p, s);
                }
                b = Mini.Downscale(bigBitmap, n);
            }
            iconCache[key] = b;
        }
        Mini.CopyPixels(g, b, (int)Math.Round(r.X), (int)Math.Round(r.Y));
    }
    public static void Disc(Graphics g, RectangleF r, Color c) { DrawIcon(g, r, c, (q, p, b) => q.FillEllipse(b, 0, 0, 24, 24)); }
    static PointF[] P(params float[] v) { var r = new PointF[v.Length / 2]; for (int i = 0; i < r.Length; i++) r[i] = new PointF(v[i * 2], v[i * 2 + 1]); return r; }
    static void FillShape(Graphics q, Pen p, Brush b, params float[] v) { q.FillPolygon(b, P(v)); q.DrawPolygon(p, P(v)); }

    public static void PlayIcon(Graphics g, RectangleF r, Color c) { DrawIcon(g, r, c, (q, p, b) => FillShape(q, p, b, 8, 5.5f, 18.5f, 12, 8, 18.5f)); }
    public static void PauseIcon(Graphics g, RectangleF r, Color c)
    {
        DrawIcon(g, r, c, (q, p, b) => { using (var a = Mini.RoundedRect(new RectangleF(6, 5, 4.2f, 14), 1.4f)) q.FillPath(b, a); using (var a = Mini.RoundedRect(new RectangleF(13.8f, 5, 4.2f, 14), 1.4f)) q.FillPath(b, a); });
    }
    public static void JumpTo(Graphics g, RectangleF r, Color c, bool history)
    {
        DrawIcon(g, r, c, (q, p, b) =>
        {
            if (history) { q.TranslateTransform(24, 0); q.ScaleTransform(-1, 1); }
            FillShape(q, p, b, 6, 6.5f, 14.5f, 12, 6, 17.5f);
            p.Width = 2.4f; q.DrawLine(p, 18.5f, 6, 18.5f, 18);
        }, history ? 1 : 0);
    }
    public static void Volume(Graphics g, RectangleF r, Color c, int v)
    {
        DrawIcon(g, r, c, (q, p, b) =>
        {
            FillShape(q, p, b, 4, 9.8f, 7, 9.8f, 11, 6, 11, 18, 7, 14.2f, 4, 14.2f);
            if (v == 0) { q.DrawLine(p, 15.5f, 9.5f, 20.5f, 14.5f); q.DrawLine(p, 20.5f, 9.5f, 15.5f, 14.5f); return; }
            q.DrawArc(p, 11.5f, 8.5f, 7, 7, -50, 100);
            if (v > 50) q.DrawArc(p, 9, 5, 14, 14, -48, 96);
        }, v == 0 ? 0 : v > 50 ? 2 : 1);
    }
    public static void Magnifier(Graphics g, RectangleF r, Color c) { DrawIcon(g, r, c, (q, p, b) => { q.DrawEllipse(p, 4, 4, 12.5f, 12.5f); q.DrawLine(p, 15, 15, 20, 20); }); }
    public static void Pin(Graphics g, RectangleF r, Color c, bool filled)
    {
        DrawIcon(g, r, c, (q, p, b) =>
        {
            var v = P(8, 4, 16, 4, 15, 10.5f, 18, 14.5f, 6, 14.5f, 9, 10.5f);
            if (filled) q.FillPolygon(b, v);
            q.DrawPolygon(p, v); q.DrawLine(p, 12, 14.5f, 12, 20.5f);
        }, filled ? 1 : 0);
    }
    public static void Gear(Graphics g, RectangleF r, Color c)
    {
        DrawIcon(g, r, c, (q, p, b) =>
        {
            q.DrawEllipse(p, 5.8f, 5.8f, 12.4f, 12.4f); q.DrawEllipse(p, 9.6f, 9.6f, 4.8f, 4.8f);
            p.Width = 2.8f;
            for (int i = 0; i < 8; i++) { double a = i * Math.PI / 4; float x = (float)Math.Cos(a), y = (float)Math.Sin(a); q.DrawLine(p, 12 + x * 7.6f, 12 + y * 7.6f, 12 + x * 9.2f, 12 + y * 9.2f); }
        });
    }
    public static void Moon(Graphics g, RectangleF r, Color c)
    {
        DrawIcon(g, r, c, (q, p, b) => { q.FillEllipse(b, 3, 3, 18, 18); q.CompositingMode = CompositingMode.SourceCopy; q.FillEllipse(Brushes.Transparent, 9.5f, 0.5f, 15, 15); });
    }
    public static void Radio(Graphics g, RectangleF r, Color c)
    {
        DrawIcon(g, r, c, (q, p, b) => { q.FillEllipse(b, 9.8f, 9.8f, 4.4f, 4.4f); foreach (var d in new[] { 11f, 18f }) { q.DrawArc(p, 12 - d / 2, 12 - d / 2, d, d, -48, 96); q.DrawArc(p, 12 - d / 2, 12 - d / 2, d, d, 132, 96); } });
    }
    public static void Plus(Graphics g, RectangleF r, Color c) { DrawIcon(g, r, c, (q, p, b) => { p.Width = 2.3f; q.DrawLine(p, 12, 5, 12, 19); q.DrawLine(p, 5, 12, 19, 12); }); }
    public static void BackArrow(Graphics g, RectangleF r, Color c) { DrawIcon(g, r, c, (q, p, b) => q.DrawLines(p, P(14.5f, 5, 7.5f, 12, 14.5f, 19))); }
    public static void Cross(Graphics g, RectangleF r, Color c) { DrawIcon(g, r, c, (q, p, b) => { q.DrawLine(p, 6, 6, 18, 18); q.DrawLine(p, 18, 6, 6, 18); }); }
    public static void CheckMark(Graphics g, RectangleF r, Color c) { DrawIcon(g, r, c, (q, p, b) => q.DrawLines(p, P(5, 12.5f, 10, 17.5f, 19, 7))); }
    public static void MusicNote(Graphics g, RectangleF r, Color c) { DrawIcon(g, r, c, (q, p, b) => { q.DrawLines(p, P(9, 17.5f, 9, 5.5f, 19, 3.5f, 19, 15.5f)); q.FillEllipse(b, 4, 14.5f, 6, 6); q.FillEllipse(b, 14, 12.5f, 6, 6); }); }
    public static void Stop(Graphics g, RectangleF r, Color c) { DrawIcon(g, r, c, (q, p, b) => { using (var a = Mini.RoundedRect(new RectangleF(6, 6, 12, 12), 2.5f)) q.FillPath(b, a); }); }
    public static void Heart(Graphics g, RectangleF r, Color c)
    {
        DrawIcon(g, r, c, (q, p, b) => { using (var a = new GraphicsPath()) { a.AddBezier(12, 20, 1, 12.5f, 4, 4.5f, 8.2f, 4.5f); a.AddBezier(8.2f, 4.5f, 10, 4.5f, 11.4f, 5.6f, 12, 7.2f); a.AddBezier(12, 7.2f, 12.6f, 5.6f, 14, 4.5f, 15.8f, 4.5f); a.AddBezier(15.8f, 4.5f, 20, 4.5f, 23, 12.5f, 12, 20); q.DrawPath(p, a); } });
    }
    public static void Shuffle(Graphics g, RectangleF r, Color c)
    {
        DrawIcon(g, r, c, (q, p, b) => { q.DrawBezier(p, 3, 7, 11, 7, 11, 17, 20, 17); q.DrawBezier(p, 3, 17, 11, 17, 11, 7, 20, 7); q.DrawLines(p, P(17.5f, 4.2f, 20.5f, 7, 17.5f, 9.8f)); q.DrawLines(p, P(17.5f, 14.2f, 20.5f, 17, 17.5f, 19.8f)); });
    }
    public static void Repeat(Graphics g, RectangleF r, Color c)
    {
        DrawIcon(g, r, c, (q, p, b) => { q.DrawLines(p, P(4, 11.5f, 4, 7, 19.5f, 7)); q.DrawLines(p, P(16.8f, 4, 20, 7, 16.8f, 10)); q.DrawLines(p, P(20, 12.5f, 20, 17, 4.5f, 17)); q.DrawLines(p, P(7.2f, 14, 4, 17, 7.2f, 20)); });
    }
    public static void Terminal(Graphics g, RectangleF r, Color c) { DrawIcon(g, r, c, (q, p, b) => { q.DrawLines(p, P(5, 7, 10, 12, 5, 17)); q.DrawLine(p, 12.5f, 17, 19, 17); }); }

    public static Bitmap ToImage(IconPainter t, Color c)
    {
        var b = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(b)) { g.SmoothingMode = SmoothingMode.AntiAlias; t(g, new RectangleF(2, 2, 28, 28), c); }
        return b;
    }
}
