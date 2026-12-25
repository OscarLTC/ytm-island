// Which browser plays the music: any one based on Chromium or Firefox that is installed, found by Platform.
// The choice is kept in the "browser" file, shared by the island and the terminal: the id of a browser, or the path of one that is not in the list.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

class Browser
{
    public string Id, Name, Exe; // the id also names its profile
    public bool IsDefault, IsFirefox; // Firefox and those based on it are driven in another way
}

static class Browsers
{
    static readonly string ChoiceFile = Path.Combine(DataFolder.Location, "browser");
    public static readonly List<Browser> All = Platform.FindBrowsers();

    // "auto" when nothing was chosen.
    public static string Choice
    {
        get
        {
            try { var c = File.Exists(ChoiceFile) ? File.ReadAllText(ChoiceFile).Trim() : ""; return c == "" ? "auto" : c; }
            catch (Exception) { return "auto"; }
        }
    }

    // Without a choice, or if it was uninstalled: the default browser, then one already used here (it may hold the session), then the first. Null if there is none.
    // Older versions skipped Firefox: if it is the default one but the session is in another browser, that one stays.
    public static Browser Current { get { return Find(Choice) ?? Automatic; } }
    public static Browser Automatic { get { return All.FirstOrDefault(b => b.IsDefault && (!b.IsFirefox || HasProfile(b))) ?? All.FirstOrDefault(HasProfile) ?? All.FirstOrDefault(b => b.IsDefault) ?? All.FirstOrDefault(); } }

    static bool HasProfile(Browser b)
    {
        return Directory.Exists(Path.Combine(DataFolder.Location, "profile-" + b.Id)) || Directory.Exists(Path.Combine(DataFolder.Location, "perfil-" + b.Id));
    }

    public static Browser Find(string idOrPath)
    {
        string wanted = idOrPath.ToLowerInvariant();
        var b = All.FirstOrDefault(x => x.Id == wanted || x.Exe == idOrPath) ?? All.FirstOrDefault(x => x.Id == wanted + "-stable" || x.Id + "-stable" == wanted); // Linux has both names
        if (b != null || !Path.IsPathRooted(idOrPath) || !File.Exists(idOrPath) || !Platform.IsChromium(idOrPath) && !Platform.IsFirefox(idOrPath)) return b;
        string id = ToId(Platform.BrowserName(idOrPath));
        if (All.Any(x => x.Id == id)) id += "-custom"; // another copy of one in the list, maybe of another version
        return new Browser { Id = id, Name = id, Exe = idOrPath, IsFirefox = Platform.IsFirefox(idOrPath) };
    }

    public static void Choose(string idOrPath)
    {
        Directory.CreateDirectory(DataFolder.Location);
        File.WriteAllText(ChoiceFile, idOrPath);
    }

    public static string ToId(string name) { return name.ToLowerInvariant().Replace(' ', '-'); }
}
