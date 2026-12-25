// ytm: YouTube Music from the terminal.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

class Item { public string Id, Title, Artist, Duration, ImageUrl; }

class View
{
    public string Kind, Title, PlaylistId; // Kind: songs | playlists | queue | help
    public List<Item> Items = new List<Item>();
    public int SelectedRow, TopRow;
}

// Calls the functions in bridge.js and reconnects if the browser went away.
static class Music
{
    static Page page;
    static readonly object gate = new object();
    static string bridge;
    static int bridgeHash; // the same in every process, unlike GetHashCode
    public static volatile bool OnlyIfOpen; // the mini window does not reopen what you closed on purpose
    public static readonly string VolumeFile = BrowserHost.DataPath(BrowserHost.Folder, "volume", "volumen");

    static void Connect()
    {
        if (page != null && page.IsAlive) return;
        if (page != null) page.Dispose();
        page = null;
        page = OnlyIfOpen ? BrowserHost.Connect() : BrowserHost.OpenBrowser();
        if (page == null) throw new Exception(Lang.T("The music is closed.", "La musica esta cerrada."));
    }

    public static object Call(string f, params object[] args)
    {
        lock (gate)
        {
            Connect();
            if (bridge == null)
                using (var s = new StreamReader(typeof(Music).Assembly.GetManifestResourceStream(Provider.Current.Bridge), Encoding.UTF8))
                    { bridge = s.ReadToEnd(); foreach (char c in bridge) bridgeHash = bridgeHash * 31 + c; }
            // The page may still hold the bridge from another version of ytm.
            bool es = Lang.Es;
            var version = "'" + bridgeHash + (es ? "es" : "en") + "'";
            var js = "window.__ytm && __ytm.version === " + version + " ? __ytm." + f + "(" + string.Join(",", args.Select(Json.ToJson)) + ") : '__missing__'";
            var r = page.Eval(js, 20000);
            if (!Equals(r, "__missing__")) return r;
            page.Eval("window.__ytm_es = " + (es ? "true" : "false") + "; " + bridge + "; __ytm.version = " + version + "; true", 5000);
            try { page.Eval("__ytm.volume(" + int.Parse(File.ReadAllText(VolumeFile)) + ")", 5000); } catch { } // no saved volume yet
            return page.Eval(js, 20000);
        }
    }

    public static List<Item> Items(string f, params object[] args)
    {
        return ToItems(Call(f, args));
    }

    public static List<Item> ToItems(object list)
    {
        return Json.AsArray(list).Select(o => new Item {
            Id = Json.Str(o, "id"), Title = Json.Str(o, "title"), Artist = Json.Str(o, "artist"), Duration = Json.Str(o, "dur"), ImageUrl = Json.Str(o, "img") }).ToList();
    }

    public static void Login()
    {
        lock (gate)
        {
            if (page != null) page.Dispose();
            page = null;
            BrowserHost.Login();
        }
    }

    public static void UseBrowser(string idOrPath)
    {
        lock (gate)
        {
            if (page != null) page.Dispose();
            page = null;
            BrowserHost.UseBrowser(idOrPath);
        }
    }

    public static void Close()
    {
        lock (gate)
        {
            if (page != null) page.Dispose();
            page = null;
            BrowserHost.CloseBrowser();
        }
    }

    public static void Logout()
    {
        lock (gate)
        {
            if (page != null) page.Dispose();
            page = null;
            BrowserHost.Logout();
        }
    }
}

static class Program
{
    const string Brand = "\x1b[38;2;255;70;85m", Muted = "\x1b[90m", Bold = "\x1b[1m", ResetCode = "\x1b[0m", Backdrop = "\x1b[48;2;45;45;52m";

    static readonly object gate = new object(); // guards all the interface state
    static readonly Stack<View> history = new Stack<View>();
    static View view;
    static object state;
    static readonly Stopwatch sinceState = Stopwatch.StartNew();
    static string message = "", input; // input != null: a search is being typed
    static DateTime messageUntil;
    static bool busy, quit, windowHidden, confirmingLogout;
    static double volumeShown = -1;
    static readonly BlockingCollection<Action> jobs = new BlockingCollection<Action>();

    static string NoIsland { get { return Lang.T("The floating island is only available on Windows for now.", "La isla flotante por ahora solo esta en Windows."); } }

    static IEnumerable<string> HelpLines { get { return AllHelpLines.Where(l => Platform.HasIsland || !l.StartsWith("m ")); } }
    static string[] AllHelpLines { get { return Lang.Es ? new[] {
        "/        buscar canciones", "p        mis playlists", "g        canciones que me gustan", "c        cola de reproduccion",
        "enter    reproducir / abrir", "a        poner despues de la actual", "esc      volver", "",
        "espacio  pausa", "n  b     siguiente / anterior", "\u2190  \u2192     retroceder / adelantar 10 s", "+  -     volumen",
        "l        me gusta", "s        mezclar la cola", "r        repetir",
        "x        quitar de la cola", "J  K     bajar / subir en la cola (o shift + flechas)", "",
        "m        tarjeta flotante", "i        iniciar sesion", "o        cerrar sesion", "d        cerrar la interfaz y dejar la musica sonando", "q        salir y parar la musica" } : new[] {
        "/        search songs", "p        my playlists", "g        liked songs", "c        queue",
        "enter    play / open", "a        play after the current song", "esc      back", "",
        "space    pause", "n  b     next / previous", "\u2190  \u2192     back / forward 10 s", "+  -     volume",
        "l        like", "s        shuffle the queue", "r        repeat",
        "x        remove from the queue", "J  K     move down / up in the queue (or shift + arrows)", "",
        "m        floating card", "i        sign in", "o        sign out", "d        close the interface, keep the music playing", "q        quit and stop the music" }; } }

    [STAThread]
    static int Main(string[] args)
    {
        bool hasConsole = true;
        try { Console.OutputEncoding = new UTF8Encoding(false); } catch (IOException) { hasConsole = false; } // ytmw.exe
        var text = string.Join(" ", args).Trim();
        try
        {
            if (text == "" && !hasConsole && Platform.HasIsland) text = "mini"; // ytmw.exe opened with a double click
            switch (text.ToLowerInvariant())
            {
                case "login": Console.WriteLine(Platform.SignInHint); Music.Login(); break;
                case "logout": Music.Logout(); Console.WriteLine(Lang.T("Signed out on this PC. Your settings were kept.", "Sesion cerrada en esta PC. Tus ajustes se conservan.")); return 0;
                case "mini": if (!Platform.HasIsland) throw new Exception(NoIsland); Platform.OpenIsland(); return 0;
                case "mini-window": Platform.RunIsland(false); return 0;
                case "mini-startup": case "mini-inicio": Platform.RunIsland(true); return 0; // the second name is in startup entries made by older versions
                case "stop": case "parar": BrowserHost.CloseBrowser(); return 0;
                case "pause": case "pausa": return Control("togglePause");
                case "next": case "siguiente": return Control("next");
                case "previous": case "anterior": return Control("previous");
                case "language": case "idioma": Console.WriteLine(Lang.T("Language: ", "Idioma: ") + Lang.Choice + "\nytm language auto | en | es"); return 0;
                case "language auto": case "language en": case "language es": case "idioma auto": case "idioma en": case "idioma es":
                    Lang.Choose(text.Substring(text.LastIndexOf(' ') + 1).ToLowerInvariant());
                    Console.WriteLine(Lang.T("Language: ", "Idioma: ") + Lang.Choice); return 0;
                case "help": case "ayuda": case "-h": case "--help": case "/?":
                    Console.WriteLine(Lang.Es ? "ytm                      abrir la interfaz\nytm <cancion o artista>  buscar y reproducir\n" +
                        (Platform.HasIsland ? "ytm mini                 ventana flotante para usar mientras juegas\n" : "") + "ytm login                iniciar sesion\nytm logout               cerrar sesion en esta PC\nytm pausa | siguiente | anterior | parar\nytm navegador            elegir el navegador que reproduce la musica\nytm idioma auto | en | es\n\nDentro de la interfaz:" :
                        "ytm                      open the interface\nytm <song or artist>     search and play\n" +
                        (Platform.HasIsland ? "ytm mini                 floating card to use while you play games\n" : "") + "ytm login                sign in\nytm logout               sign out on this PC\nytm pause | next | previous | stop\nytm browser              choose the browser that plays the music\nytm language auto | en | es\n\nInside the interface:");
                    foreach (var l in HelpLines) Console.WriteLine("  " + l);
                    return 0;
            }
            if (text.ToLowerInvariant() == "login") text = "";
            var word = text.Split(' ')[0].ToLowerInvariant();
            if (word == "browser" || word == "navegador") return ChooseBrowser(text.Substring(word.Length).Trim());
            RunInterface(text);
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine("ytm: " + RootMessage(e)); return 1; }
    }

    static int ChooseBrowser(string wanted)
    {
        bool auto = wanted.ToLowerInvariant() == "auto";
        var b = wanted == "" ? null : auto ? Browsers.Automatic : Browsers.Find(wanted);
        if (b != null)
        {
            Music.UseBrowser(auto ? "auto" : Browsers.All.Contains(b) ? b.Id : b.Exe);
            Console.WriteLine(Lang.T("The music now opens in: ", "La musica ahora se abre en: ") + b.Id + "\n" + Lang.T("Each browser has its own session. To sign in: ytm login", "Cada navegador tiene su propia sesion. Para iniciarla: ytm login"));
            return 0;
        }
        if (Browsers.All.Count == 0) throw new Exception(Platform.NoBrowser);
        if (wanted != "" && !auto) Console.WriteLine(Lang.T("Not found, or not based on Chromium or Firefox: ", "No existe o no esta basado en Chromium ni Firefox: ") + wanted + "\n");
        var current = Browsers.Current;
        foreach (var x in Browsers.All) Console.WriteLine((x.Id == current.Id ? "* " : "  ") + x.Id.PadRight(28) + x.Exe);
        if (Browsers.All.All(x => x.Id != current.Id)) Console.WriteLine("* " + current.Id.PadRight(28) + current.Exe);
        Console.WriteLine("\nytm browser auto | " + Lang.T("<name> | <path>", "<nombre> | <ruta>"));
        return wanted == "" ? 0 : 1;
    }

    static int Control(string command)
    {
        if (!BrowserHost.IsOpen() && Platform.WakeIsland(command)) return 0;
        if (!BrowserHost.IsOpen()) { Console.WriteLine(Lang.T("No music is open.", "No hay musica abierta.")); return 1; }
        Music.Call(command);
        return 0;
    }

    public static string RootMessage(Exception e)
    {
        while (e is AggregateException && e.InnerException != null) e = e.InnerException;
        return e is OperationCanceledException ? Lang.T("YouTube Music took too long to respond.", "YouTube Music tardo demasiado en responder.") : e.Message;
    }

    // ---------- Interface ----------

    static void RunInterface(string initialQuery)
    {
        if (Console.IsOutputRedirected || Console.IsInputRedirected) throw new Exception(Lang.T("The interface needs a terminal.", "La interfaz necesita una terminal."));
        Platform.EnableAnsi();
        Platform.MarkTerminalOpen();
        view = new View { Kind = "help", Title = Lang.T("Shortcuts", "Atajos") };
        Console.TreatControlCAsInput = true;
        WriteOut("\x1b[?1049h\x1b[?25l\x1b[2J");
        try
        {
            new Thread(WorkerLoop) { IsBackground = true }.Start();
            new Thread(PollLoop) { IsBackground = true }.Start();
            RunJob(Lang.T("Opening YouTube Music...", "Abriendo YouTube Music..."), () =>
            {
                var e = Music.Call("state");
                lock (gate) { state = e; sinceState.Restart(); }
                if (initialQuery != "") SearchFor(initialQuery, true);
                else if (Json.Bool(e, "signedIn")) OpenPlaylists();
                else Notify(Lang.T("Press i to sign in, or / to search.", "Pulsa i para iniciar sesion, o / para buscar."), 60);
            });
            var last = Stopwatch.StartNew();
            bool dirty = true;
            while (!quit)
            {
                while (Console.KeyAvailable) { HandleKey(Console.ReadKey(true)); dirty = true; }
                if (dirty || last.ElapsedMilliseconds > 200) { Render(); last.Restart(); dirty = false; }
                Thread.Sleep(15);
            }
        }
        finally { WriteOut("\x1b[0m\x1b[?25h\x1b[?1049l"); }
        if (stopOnExit) BrowserHost.CloseBrowser();
    }
    static bool stopOnExit;

    static void WorkerLoop()
    {
        foreach (var t in jobs.GetConsumingEnumerable())
        {
            try { t(); }
            catch (Exception e) { Notify(RootMessage(e), 6); }
            lock (gate) busy = jobs.Count > 0;
        }
    }

    static void RunJob(string notice, Action a)
    {
        lock (gate) { busy = true; if (notice != null) { message = notice; messageUntil = DateTime.MaxValue; } }
        jobs.Add(() => { try { a(); } finally { lock (gate) if (notice != null && message == notice) message = ""; } });
    }

    static void Notify(string m, int seconds) { lock (gate) { message = m; messageUntil = DateTime.Now.AddSeconds(seconds); } }

    static void PollLoop()
    {
        while (true)
        {
            Thread.Sleep(500);
            Lang.Reload();
            bool waiting; lock (gate) waiting = state == null || busy;
            if (waiting) continue;
            try
            {
                var e = Music.Call("state");
                bool changed;
                lock (gate)
                {
                    changed = Json.Str(e, "id") != Json.Str(state, "id") || Json.Num(e, "queued") != Json.Num(state, "queued");
                    state = e; sinceState.Restart();
                }
                if (!windowHidden && Json.Bool(e, "playing") && !Json.Bool(e, "ad") && Json.Num(e, "t") > 0.5) { Platform.HideWindow(); windowHidden = true; }
                if (changed) RefreshQueue();
            }
            catch (Exception ex) { windowHidden = false; Notify(RootMessage(ex), 4); }
        }
    }

    static void RefreshQueue()
    {
        View v; lock (gate) v = view;
        if (v.Kind != "queue") return;
        var items = Music.Items("queue");
        lock (gate) { v.Items = items; v.SelectedRow = Math.Max(0, Math.Min(v.SelectedRow, items.Count - 1)); }
    }

    static void ShowView(View v)
    {
        lock (gate)
        {
            if (view.Kind != "help" && view.Kind != v.Kind) history.Push(view);
            view = v;
            if (v.Items.Count == 0 && v.Kind != "help") Notify(Lang.T("Nothing here.", "No hay nada aqui."), 4);
        }
    }

    static void SearchFor(string q, bool playFirst)
    {
        var items = Music.Items("search", q);
        ShowView(new View { Kind = "songs", Title = Lang.T("Search: ", "Buscar: ") + q, Items = items });
        if (playFirst && items.Count > 0) Music.Call("playSong", items[0].Id, null);
    }

    static void OpenPlaylists() { ShowView(new View { Kind = "playlists", Title = Lang.T("My playlists", "Mis playlists"), Items = Music.Items("playlists") }); }
    static void OpenPlaylist(string id, string title) { ShowView(new View { Kind = "songs", Title = title, PlaylistId = id, Items = Music.Items("playlist", id) }); }

    static void SendCommand(string f, params object[] a) { RunJob(null, () => Music.Call(f, a)); }

    static bool RequireSignIn()
    {
        lock (gate) if (Json.Bool(state, "signedIn")) return true;
        Notify(Lang.T("Sign in for that: press i.", "Para eso inicia sesion: pulsa i."), 5);
        return false;
    }

    static void SignOut()
    {
        RunJob(Lang.T("Signing out...", "Cerrando sesion..."), () => {
            windowHidden = false;
            Music.Logout();
            lock (gate) { history.Clear(); view = new View { Kind = "help", Title = Lang.T("Shortcuts", "Atajos") }; }
            var e = Music.Call("state"); // open again, now without an account
            lock (gate) { state = e; sinceState.Restart(); }
            Notify(Lang.T("Signed out. Press i to sign in, or / to search.", "Sesion cerrada. Pulsa i para iniciar sesion, o / para buscar."), 10);
        });
    }

    static void HandleKey(ConsoleKeyInfo k)
    {
        if (k.Key == ConsoleKey.C && (k.Modifiers & ConsoleModifiers.Control) != 0) { stopOnExit = true; quit = true; return; }
        lock (gate)
        {
            if (input != null)
            {
                if (k.Key == ConsoleKey.Escape) input = null;
                else if (k.Key == ConsoleKey.Backspace) { if (input.Length > 0) input = input.Substring(0, input.Length - 1); }
                else if (k.Key == ConsoleKey.Enter)
                {
                    var q = input.Trim(); input = null;
                    if (q != "") RunJob(Lang.T("Searching...", "Buscando..."), () => SearchFor(q, false));
                }
                else if (!char.IsControl(k.KeyChar)) input += k.KeyChar;
                return;
            }

            if (confirmingLogout)
            {
                confirmingLogout = false; message = "";
                char c = char.ToLowerInvariant(k.KeyChar);
                if (c == 'y' || c == 's') SignOut();
                return;
            }

            int n = view.Items.Count, page = Math.Max(1, ViewHeight() - 8);
            bool shift = (k.Modifiers & ConsoleModifiers.Shift) != 0;
            if (shift && (k.Key == ConsoleKey.UpArrow || k.KeyChar == 'K')) { MoveSong(-1); return; }
            if (shift && (k.Key == ConsoleKey.DownArrow || k.KeyChar == 'J')) { MoveSong(1); return; }
            switch (k.Key)
            {
                case ConsoleKey.Delete: RemoveSong(); return;
                case ConsoleKey.UpArrow: Advance(-1); return;
                case ConsoleKey.DownArrow: Advance(1); return;
                case ConsoleKey.PageUp: Advance(-page); return;
                case ConsoleKey.PageDown: Advance(page); return;
                case ConsoleKey.Home: Advance(-n); return;
                case ConsoleKey.End: Advance(n); return;
                case ConsoleKey.LeftArrow: SendCommand("seekBy", -10); return;
                case ConsoleKey.RightArrow: SendCommand("seekBy", 10); return;
                case ConsoleKey.Escape: case ConsoleKey.Backspace: if (history.Count > 0) view = history.Pop(); return;
                case ConsoleKey.Enter: PickItem(); return;
            }
            switch (char.ToLowerInvariant(k.KeyChar))
            {
                case 'k': Advance(-1); break;
                case 'j': Advance(1); break;
                case '/': input = ""; break;
                case '?': case 'h': ShowView(new View { Kind = "help", Title = Lang.T("Shortcuts", "Atajos") }); break;
                case 'p': if (RequireSignIn()) RunJob(Lang.T("Loading playlists...", "Cargando playlists..."), OpenPlaylists); break;
                case 'g': if (RequireSignIn()) RunJob(Lang.T("Loading...", "Cargando..."), () => OpenPlaylist(Provider.Current.LikedPlaylist, Lang.T("Like", "Me gusta"))); break;
                case 'c':
                    RunJob(null, () => {
                        var v = new View { Kind = "queue", Title = Lang.T("Queue", "Cola"), Items = Music.Items("queue") };
                        lock (gate) v.SelectedRow = Math.Max(0, Math.Min((int)Json.Num(state, "index"), v.Items.Count - 1));
                        ShowView(v);
                    });
                    break;
                case 'a':
                    if (n > 0 && view.Kind == "songs")
                    {
                        var it = view.Items[view.SelectedRow];
                        if (Json.Num(state, "queued") == 0) SendCommand("playSong", it.Id, null);
                        else RunJob(null, () => { Music.Call("playNext", it.Id); Notify(Lang.T("Up next: ", "Sigue: ") + it.Title, 3); });
                    }
                    break;
                case 'x': RemoveSong(); break;
                case ' ': SendCommand("togglePause"); break;
                case 'n': SendCommand("next"); break;
                case 'b': SendCommand("previous"); break;
                case 's': RunJob(null, () => { Music.Call("shuffle"); Notify(Lang.T("Queue shuffled", "Cola mezclada"), 3); Thread.Sleep(300); RefreshQueue(); }); break;
                case 'r': SendCommand("toggleRepeat"); break;
                case 'l': if (RequireSignIn()) SendCommand("toggleLike"); break;
                case '+': case '=': Volume(5); break;
                case '-': Volume(-5); break;
                case 'i':
                    RunJob(Platform.SignInHint, () => {
                        windowHidden = false;
                        Music.Login();
                        var e = Music.Call("state");
                        lock (gate) { state = e; sinceState.Restart(); }
                        if (Json.Bool(e, "signedIn")) OpenPlaylists(); else Notify(Lang.T("You did not sign in.", "No se inicio sesion."), 5);
                    });
                    break;
                case 'o':
                    if (state == null) break; // still opening
                    if (!Json.Bool(state, "signedIn")) { Notify(Lang.T("You are not signed in.", "No has iniciado sesion."), 4); break; }
                    confirmingLogout = true;
                    message = Lang.T("Sign out on this PC? The music will stop. y = yes, any other key = no", "Cerrar sesion en esta PC? La musica se detendra. s = si, otra tecla = no"); messageUntil = DateTime.MaxValue;
                    break;
                case 'm': if (Platform.HasIsland) Platform.OpenIsland(); else Notify(NoIsland, 5); break;
                case 'd': quit = true; break;
                case 'q': stopOnExit = true; quit = true; break;
            }
        }
    }

    static void Volume(int delta)
    {
        if (state == null) return;
        if (volumeShown < 0) volumeShown = Json.Num(state, "vol");
        volumeShown = Math.Max(0, Math.Min(100, volumeShown + delta));
        var v = volumeShown;
        RunJob(null, () => { Music.Call("volume", v); File.WriteAllText(Music.VolumeFile, ((int)v).ToString()); var e = Music.Call("state"); lock (gate) { state = e; sinceState.Restart(); if (volumeShown == v) volumeShown = -1; } });
    }

    static void Advance(int d)
    {
        if (view.Kind == "help") view.TopRow = Math.Max(0, Math.Min(HelpLines.Count() - ListRows(), view.TopRow + d)); // it may not fit
        else view.SelectedRow = Math.Max(0, Math.Min(view.Items.Count - 1, view.SelectedRow + d));
    }

    // The list changes at once; the page confirms it right after.
    static void RemoveSong()
    {
        if (view.Kind != "queue" || view.Items.Count == 0) return;
        int i = view.SelectedRow; var it = view.Items[i];
        var l = new List<Item>(view.Items); l.RemoveAt(i);
        view.Items = l; view.SelectedRow = Math.Max(0, Math.Min(i, l.Count - 1));
        EditQueue("remove", i, it.Id);
    }

    static void MoveSong(int d)
    {
        int i = view.SelectedRow, to = i + d;
        if (view.Kind != "queue" || to < 0 || to >= view.Items.Count) return;
        var it = view.Items[i];
        var l = new List<Item>(view.Items); l.RemoveAt(i); l.Insert(to, it);
        view.Items = l; view.SelectedRow = to;
        EditQueue("move", i, to, it.Id);
    }

    static void EditQueue(string f, params object[] a)
    {
        RunJob(null, () => {
            try { Music.Call(f, a); }
            finally
            {
                if (jobs.Count == 0) // with several edits in a row, only the last one reads the queue again
                {
                    var e = Music.Call("state");
                    lock (gate) { state = e; sinceState.Restart(); }
                    RefreshQueue();
                }
            }
        });
    }

    static void PickItem()
    {
        if (view.Items.Count == 0) return;
        var v = view; var it = v.Items[v.SelectedRow]; int i = v.SelectedRow;
        if (v.Kind == "playlists") RunJob(Lang.T("Opening ", "Abriendo ") + it.Title + "...", () => OpenPlaylist(it.Id, it.Title));
        else if (v.Kind == "queue") SendCommand("jumpTo", i, it.Id);
        else SendCommand("playSong", it.Id, v.PlaylistId);
    }

    // ---------- Drawing ----------

    static int ViewWidth() { return Math.Max(30, Console.WindowWidth); }
    static int ListRows() { return ViewHeight() - 7; }
    static int ViewHeight() { return Math.Max(10, Console.WindowHeight); }
    static string[] previousLines = new string[0];
    static int lastWidth;

    static void Render()
    {
        int w = ViewWidth(), h = ViewHeight();
        var l = new List<string>();
        lock (gate)
        {
            var e = state;
            string id = Json.Str(e, "id"), rep = Json.Str(e, "repeat");
            var rightText = (rep == "ALL" ? Lang.T("repeat all", "repetir todo") : rep == "ONE" ? Lang.T("repeat one", "repetir una") : "");
            var pos = view.Items.Count > 0 ? (view.SelectedRow + 1) + "/" + view.Items.Count : "";
            l.Add(" " + Brand + Bold + "ytm" + ResetCode + "  " + FitText(view.Title, w - 7 - pos.Length) + Muted + pos + ResetCode);
            l.Add("");

            int rows = ListRows();
            if (view.Kind == "help")
                {
                var help = HelpLines.ToArray();
                for (int i = 0; i < rows; i++) { int n = i + view.TopRow; l.Add(n < help.Length ? "   " + FitText(help[n], w - 4) : ""); }
            }
            else
            {
                if (view.SelectedRow < view.TopRow) view.TopRow = view.SelectedRow;
                if (view.SelectedRow >= view.TopRow + rows) view.TopRow = view.SelectedRow - rows + 1;
                int nowIndex = (int)Json.Num(e, "index");
                for (int f = 0; f < rows; f++)
                {
                    int i = view.TopRow + f;
                    if (i >= view.Items.Count) { l.Add(""); continue; }
                    var it = view.Items[i];
                    bool current = view.Kind == "queue" ? i == nowIndex : it.Id == id && id != "";
                    int usable = w - 4 - 9, a = Math.Max(10, usable * 55 / 100), b = usable - a - 2;
                    l.Add((i == view.SelectedRow ? Backdrop : "") + " " + (current ? Brand + "\u25ba" : " ") + " " + FitText(it.Title, a) +
                          (current ? "\x1b[39m" : "") + "  " + Muted + FitText(it.Artist, b) + it.Duration.PadLeft(8) + "  " + ResetCode);
                }
            }

            l.Add(Muted + new string('\u2500', w) + ResetCode);
            double t = Json.Num(e, "t"), d = Json.Num(e, "d");
            bool playing = Json.Bool(e, "playing");
            if (playing) t = Math.Min(d, t + sinceState.Elapsed.TotalSeconds);
            if (id == "") { l.Add(Muted + "   " + Lang.T("Nothing playing", "Nada sonando") + ResetCode); l.Add(""); }
            else
            {
                var what = Json.Bool(e, "ad") ? Lang.T("Ad", "Anuncio") : Json.Str(e, "title") + "  \u00b7  " + Json.Str(e, "artist");
                var icon = Json.Bool(e, "loading") ? "\u2026" : playing ? "\u25ba" : "\u2016";
                l.Add(" " + Brand + icon + ResetCode + " " + Bold + FitText(what, w - 6 - rightText.Length) + ResetCode + (Json.Bool(e, "liked") ? Brand + "\u2665" + ResetCode : " ") + " " + Muted + rightText + ResetCode);
                var vol = volumeShown >= 0 ? volumeShown : Json.Num(e, "vol");
                var info = "  " + FormatTime(t) + " / " + FormatTime(d) + "   vol " + vol;
                int barLength = Math.Max(5, w - 4 - info.Length), filledLength = d > 0 ? (int)(barLength * t / d) : 0;
                l.Add("   " + Brand + new string('\u2501', filledLength) + ResetCode + Muted + new string('\u2501', barLength - filledLength) + info + ResetCode);
            }
            l.Add("");
            if (message != "" && DateTime.Now > messageUntil) message = "";
            if (input != null) l.Add(" " + Brand + "/" + ResetCode + " " + TakeLast(input, w - 6) + "\u2588");
            else if (message != "") l.Add(" " + FitText(message, w - 2));
            else l.Add(Muted + " " + FitText(Lang.T("-/+ volume  " + (Platform.HasIsland ? "m card  " : "") + "/ search  p playlists  ? shortcuts  q quit", "-/+ volumen  " + (Platform.HasIsland ? "m tarjeta  " : "") + "/ buscar  p playlists  ? atajos  q salir"), w - 2) + ResetCode);
        }

        var sb = new StringBuilder();
        if (w != lastWidth || l.Count != previousLines.Length) { sb.Append("\x1b[0m\x1b[2J"); previousLines = new string[l.Count]; lastWidth = w; }
        for (int i = 0; i < l.Count; i++)
            if (l[i] != previousLines[i]) { sb.Append("\x1b[").Append(i + 1).Append(";1H\x1b[0m\x1b[K").Append(l[i]); previousLines[i] = l[i]; }
        if (sb.Length > 0) WriteOut(sb.ToString());
    }

    static string FormatTime(double s) { int n = (int)s; return n >= 3600 ? n / 3600 + ":" + (n / 60 % 60).ToString("00") + ":" + (n % 60).ToString("00") : n / 60 + ":" + (n % 60).ToString("00"); }

    static int CellWidth(string g)
    {
        int c = char.ConvertToUtf32(g, 0);
        if (c < 32) return 0;
        if ((c >= 0x1100 && c <= 0x115F) || (c >= 0x2E80 && c <= 0xA4CF) || (c >= 0xAC00 && c <= 0xD7A3) || (c >= 0xF900 && c <= 0xFAFF) ||
            (c >= 0xFE30 && c <= 0xFE6F) || (c >= 0xFF00 && c <= 0xFF60) || (c >= 0xFFE0 && c <= 0xFFE6) || c >= 0x1F300) return 2;
        return 1;
    }

    // Trims or pads to exactly n columns.
    static string FitText(string s, int n)
    {
        if (n <= 0) return "";
        var sb = new StringBuilder(); int w = 0;
        var en = StringInfo.GetTextElementEnumerator(s ?? "");
        while (en.MoveNext())
        {
            var g = en.GetTextElement(); int a;
            try { a = CellWidth(g); } catch { continue; }
            if (a == 0) continue;
            if (w + a > n)
            {
                while (w > n - 1 && sb.Length > 0) { sb.Length--; w--; }
                sb.Append('\u2026'); w++;
                break;
            }
            sb.Append(g); w += a;
        }
        return sb.ToString() + new string(' ', Math.Max(0, n - w));
    }

    static string TakeLast(string s, int n) { return s.Length <= n ? s : s.Substring(s.Length - n); }

    static Stream output;
    static void WriteOut(string s)
    {
        if (output == null) output = Console.OpenStandardOutput();
        var b = Encoding.UTF8.GetBytes(s);
        output.Write(b, 0, b.Length); output.Flush();
    }
}
