# Contributing

Thanks for helping out.

## Reporting a bug

Open an issue with your system and its version, your browser, what you did and what happened. Please do not attach anything from `~\.ytm`: it contains your signed-in browser profile.

## Building

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Destination .\bin -NoPath
```

On Linux and macOS: `./build.sh ./bin`

To test without touching your own music or settings, use a separate data folder:

```powershell
$env:YTM_DIR = "$PWD\bin\data"
.\bin\ytm.exe mini
```

## Good to know

- Everything except `Platform.Unix.cs` is also built by the compiler that ships with Windows, which only supports **C# 5**: no `?.`, no `$""` strings, no expression-bodied members.
- Please keep it free of dependencies.
- Code, comments and commit messages are in English. Follow the surrounding style. The few Spanish names left (`parar`, `tarjeta`...) keep older commands and data files working.
- Every visible string goes through `Lang.T("English", "Spanish")`. If you do not speak Spanish, repeat the English text and mention it in the pull request.
- What depends on the system goes in `Platform.Windows.cs` and `Platform.Unix.cs`, which have the same members.
- `src/providers/youtube-music.js` depends on YouTube Music's page. Test changes both signed in and signed out when you can.

## Releasing

1. Set the version in `src/Lang.cs`, and its date in `CHANGELOG.md`.
2. Push a tag with that version, such as `v2.0.0`. The `Release` workflow builds every download and leaves them in a draft release.
3. Try the downloads, then publish the draft.
