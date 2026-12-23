// Interface language: Spanish when Windows is in Spanish, English otherwise. YTM_LANG=en or es overrides it.
using System;
using System.Globalization;
using System.Reflection;

[assembly: AssemblyTitle("ytm-island")]
[assembly: AssemblyProduct("ytm-island")]
[assembly: AssemblyDescription("YouTube Music from your terminal, with a floating island for gaming")]
[assembly: AssemblyVersion("1.0.0.0")]

static class Lang
{
    public static readonly bool Es = (Environment.GetEnvironmentVariable("YTM_LANG") ?? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName).ToLowerInvariant() == "es";
    public static string T(string en, string es) { return Es ? es : en; }
}