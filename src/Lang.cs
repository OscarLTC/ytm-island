// Interface language. By default it follows Windows: Spanish when Windows is in Spanish, English otherwise.
// The choice is kept in the "language" file, shared by the card and the terminal. YTM_LANG=en or es overrides it.
using System;
using System.Globalization;
using System.IO;
using System.Reflection;

[assembly: AssemblyTitle("ytm-island")]
[assembly: AssemblyProduct("ytm-island")]
[assembly: AssemblyDescription("YouTube Music from your terminal, with a floating island for gaming")]
[assembly: AssemblyVersion("1.3.0.0")]

static class DataFolder
{
    // Outside AppData, so it is the same folder no matter where it is launched from.
    public static readonly string Location = Environment.GetEnvironmentVariable("YTM_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ytm");
}

static class Lang
{
    public static readonly string[] Choices = { "auto", "en", "es" };
    static readonly string LanguageFile = Path.Combine(DataFolder.Location, "language");
    static readonly string forced = Valid(Environment.GetEnvironmentVariable("YTM_LANG"));
    static volatile string choice = "auto";
    static volatile bool es;

    static Lang() { es = IsSpanish(choice); Reload(); }

    public static bool Es { get { return es; } }
    public static string Choice { get { return forced ?? choice; } }
    public static string T(string en, string es) { return Es ? es : en; }

    public static void Choose(string language)
    {
        Directory.CreateDirectory(DataFolder.Location);
        File.WriteAllText(LanguageFile, language);
        Reload();
    }

    // Picks up a change made here or in another ytm window. True if the visible language is now different.
    public static bool Reload()
    {
        string saved;
        try { saved = File.Exists(LanguageFile) ? Valid(File.ReadAllText(LanguageFile)) : "auto"; } catch (Exception) { return false; }
        if (saved == null) return false; // being written right now
        choice = saved;
        bool before = es; es = IsSpanish(Choice);
        return es != before;
    }

    static string Valid(string language)
    {
        language = (language ?? "").Trim().ToLowerInvariant();
        return Array.IndexOf(Choices, language) >= 0 ? language : null;
    }

    static bool IsSpanish(string language) { return (language == "auto" ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : language) == "es"; }
}
