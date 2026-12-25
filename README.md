<p align="center">
  <img src="docs/banner.png" alt="ytm-island: YouTube Music from your terminal, with a floating island for gaming" width="100%">
</p>

<p align="center">
  <a href="https://github.com/OscarLTC/ytm-island/actions/workflows/build.yml"><img src="https://github.com/OscarLTC/ytm-island/actions/workflows/build.yml/badge.svg" alt="Build status"></a>
  <a href="https://github.com/OscarLTC/ytm-island/releases/latest"><img src="https://img.shields.io/github/v/release/OscarLTC/ytm-island?color=ff4655" alt="Latest release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-ff4655" alt="MIT license"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078d4" alt="Windows 10 and 11">
  <img src="https://img.shields.io/badge/terminal-Linux%20%7C%20macOS-f5a623" alt="Terminal player on Linux and macOS">
  <img src="https://img.shields.io/badge/C%23-.NET%20Framework%204-512bd4" alt="C# on .NET Framework 4">
  <img src="https://img.shields.io/badge/dependencies-none-2ea44f" alt="No dependencies">
</p>

**ytm-island** is a small, unofficial YouTube Music client. It is made for Windows, and its terminal player also runs on Linux and macOS. Type `ytm` for a keyboard-driven terminal player, or `ytm mini` for a floating island that sits on top of your game and gets out of the way.

It plays through the official YouTube Music web player in your own browser, signed in with your own account. No API keys, and nothing to install besides the app itself.

<p align="center">
  <img src="docs/demo.gif" alt="The pill opens into a card, then a panel with songs, settings and themes">
</p>

## Features

**Floating island**

- A pill that opens into a player when you hover over it, and into a full panel when you need more
- Recommendations, search, your playlists, the queue and time-synced lyrics
- Drag the songs in the queue to reorder them, or remove them with the cross
- Like, shuffle, repeat, song radio, add to playlist and a sleep timer with fade-out
- Never takes keyboard focus from your game unless you are typing in it
- Game mode: turns subtle, or hides completely, when a fullscreen game is in front
- Click-through mode, so clicks go straight to whatever is underneath
- Six themes, including one that follows the album art, plus eight accent options
- Adjustable size, opacity and position, and global shortcuts you can change
- Can start with Windows
- Frees the browser's memory after 10 minutes paused, and picks up where you left off

**Terminal player**

- Search, playlists, liked songs and queue, all from the keyboard. Remove songs from the queue with `x` and move them with `Shift+↑` / `Shift+↓`
- One-line commands for scripts: `ytm pause`, `ytm next`, `ytm daft punk`
- Close the interface and keep the music playing

The interface is in English or Spanish. It follows the language of your Windows, and you can change it in **Settings → General → Language** or with `ytm language en`.

## Screenshots

| Lyrics | Themes |
| :---: | :---: |
| <img src="docs/lyrics.png" alt="Time-synced lyrics" width="420"> | <img src="docs/themes.png" alt="Theme and accent settings" width="420"> |
| **Settings** | **Light theme** |
| <img src="docs/settings.png" alt="General settings" width="420"> | <img src="docs/light.png" alt="Light theme" width="420"> |

<p align="center">
  <img src="docs/terminal.png" alt="The terminal player showing search results" width="860">
</p>

## Install

You need Windows 10 or 11 and a [browser based on Chromium or Firefox](#browsers). Edge, which comes with Windows, is enough.

1. Download [**ytm-windows.zip**](https://github.com/OscarLTC/ytm-island/releases/latest/download/ytm-windows.zip) and extract it into a folder where it can stay.
2. Open `ytmw.exe` for the floating island, or `ytm.exe` for the terminal player.
3. To sign in, use **Settings → Account** in the island, or press `i` in the terminal player.

The files are not signed, so Windows may warn you the first time: choose **More info → Run anyway**. If you prefer not to, build it yourself as explained below; it takes a few seconds. Every release has a `SHA256SUMS.txt` to check the downloads.

To use the `ytm` command from any terminal, add that folder to your `PATH`.

### Build it on Windows

The build script uses the C# compiler that already ships with Windows, so there is no SDK to install.

1. Download this repository (**Code → Download ZIP**) and extract it, or clone it with `git clone https://github.com/OscarLTC/ytm-island.git`.
2. Open PowerShell in that folder and run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\build.ps1
   ```

3. Open a new terminal and sign in with `ytm login`.

`build.ps1` puts `ytm.exe` and `ytmw.exe` in `~\.local\bin` and adds that folder to your user `PATH`. Use `-Destination <folder>` to install elsewhere, or `-NoPath` to leave `PATH` alone.

### Linux and macOS

Only the terminal player is available there, not the island. It is tested on Linux with Chrome; **macOS is experimental** and has not been tried on a real Mac yet.

You need a [browser based on Chromium or Firefox](#browsers). On Linux, the Snap and Flatpak versions of the browser do not work.

Choose `linux-x64`, `linux-arm64`, `macos-arm64` (Apple silicon) or `macos-x64` (Intel), and run:

```sh
name=linux-x64
mkdir -p ~/.local/bin
curl -fL https://github.com/OscarLTC/ytm-island/releases/latest/download/ytm-$name.tar.gz | tar xz -C ~/.local/bin ./ytm
~/.local/bin/ytm login
```

If `~/.local/bin` is in your `PATH`, `ytm` is enough. On macOS, download it with `curl` as above: the file is not notarized, so macOS blocks it when it comes from a browser.

To build it instead, install the [.NET 10 SDK](https://dotnet.microsoft.com/download) and run `./build.sh`.

The browser window appears for a few seconds when the music opens, and then stays minimized. Closing it stops the music. On macOS, after signing in, quit that browser with Cmd+Q.

### Browsers

ytm-island finds any installed browser based on Chromium or Firefox.

| | Browsers |
| --- | --- |
| Tested | Chrome, Edge, Opera, Opera GX, Vivaldi, Chromium, Firefox, Zen, LibreWolf and Waterfox |
| Should work | Brave and other browsers based on Chromium or Firefox |
| Not supported | Safari |

It uses your default browser if it is one of them. To choose another one, use **Settings → General → Browser** in the island, or `ytm browser`. If yours is not in the list, give its path: `ytm browser "C:\Apps\Thorium\thorium.exe"`. Each browser has its own session, so you may have to sign in again.

Firefox and those based on it open no window at all, but use at least a third more memory.

### About signing in

Signing in is optional. Without an account you can still search and play, but not see your playlists or like songs.

## Usage

| Command | What it does |
| --- | --- |
| `ytm` | Open the terminal player |
| `ytm <song or artist>` | Search and play the first result |
| `ytm mini` | Open the floating island |
| `ytm login` | Sign in |
| `ytm logout` | Sign out on this PC, keeping your settings |
| `ytm pause` / `next` / `previous` | Control playback |
| `ytm browser` | List the browsers found. Add `auto`, a name or a path to choose one |
| `ytm language auto` / `en` / `es` | Change the interface language |
| `ytm stop` | Stop the music and close the player |
| `ytm help` | List every command and key |

### Global shortcuts

These work from any window while the island is open. Change them in **Settings → Shortcuts**.

| Shortcut | Action |
| --- | --- |
| `Ctrl+Alt+P` | Play / pause |
| `Ctrl+Alt+→` / `Ctrl+Alt+←` | Next / previous |
| `Ctrl+Alt+↑` / `Ctrl+Alt+↓` | Volume up / down |
| `Ctrl+Alt+B` | Search |
| `Ctrl+Alt+F` | Keep the island open |
| `Ctrl+Alt+H` | Hide the island |
| `Ctrl+Alt+T` | Click-through |

"Like" has no shortcut until you give it one.

### Environment variables

| Variable | Purpose |
| --- | --- |
| `YTM_LANG` | `en` or `es`, to override the language chosen in the settings |
| `YTM_DIR` | Folder for settings and the browser profile (default `~\.ytm`) |

## How it works

```mermaid
flowchart LR
    A["Terminal player"] --> E["Engine"]
    B["Floating island"] --> E
    E -- "DevTools or Marionette, on this PC only" --> C["Your browser,<br/>hidden, own profile"]
    C --> D["music.youtube.com"]
```

ytm-island opens your browser in the background with a separate profile, loads YouTube Music and controls that page through the Chrome DevTools Protocol, or Marionette in Firefox. The audio always comes from the official player, so your subscription, history and recommendations work as usual.

| File | Role |
| --- | --- |
| [`src/Engine.cs`](src/Engine.cs) | Finds, starts, hides and talks to the browser |
| [`src/Firefox.cs`](src/Firefox.cs) | The same for Firefox and those based on it |
| [`src/Browsers.cs`](src/Browsers.cs) | Remembers which browser to use |
| [`src/Provider.cs`](src/Provider.cs) | Describes the music service |
| [`src/providers/youtube-music.js`](src/providers/youtube-music.js) | Runs in the page: search, queue, lyrics, playback |
| [`src/Platform.Windows.cs`](src/Platform.Windows.cs), [`src/Platform.Unix.cs`](src/Platform.Unix.cs) | What depends on each system |
| [`src/Program.cs`](src/Program.cs) | Commands and terminal player |
| [`src/Mini.cs`](src/Mini.cs) | Floating island |
| [`src/Lang.cs`](src/Lang.cs) | English and Spanish text |

## Privacy and security

- You sign in on Google's own page, in a regular browser window. ytm-island never sees your password.
- Your session stays in the browser profile under `~\.ytm`. Treat that folder like any browser profile and do not share it.
- Signing out deletes that browser profile from this PC. If you change your default browser, each one has its own profile and session. To end the session on Google's side too, remove the device in your Google account.
- There is no telemetry and no server. The app only talks to YouTube and its image hosts.
- While music is open, the browser listens on a remote control port reachable only from your own PC. Any program already running on your PC could use it to control that profile.

## Limitations

- YouTube Music only plays inside a browser, and that is most of the memory in use: around 300 MB while playing. The island itself takes about 20 MB.
- It relies on how the YouTube Music page works today, so a change on YouTube's side can break features until they are updated.
- It does not block ads. Without YouTube Premium you will hear them.
- Synced lyrics depend on the song. Some have plain lyrics, and some have none.
- Games in exclusive fullscreen draw over every other window, so the island may not be visible. Borderless windowed mode works best.
- Some games, especially with anti-cheat or running as administrator, may not let global shortcuts through.

## Uninstall

1. Turn off **Settings → Start with Windows** if you enabled it, then run `ytm stop`.
2. Delete `ytm.exe` and `ytmw.exe` from `~\.local\bin`.
3. Delete `~\.ytm` to remove your settings and the signed-in profile.

## Contributing

Bug reports and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md).

## License

[MIT](LICENSE).

ytm-island is an independent project, not affiliated with, endorsed by or sponsored by Google or YouTube. YouTube and YouTube Music are trademarks of Google LLC. Song titles and album art in the screenshots belong to their owners. You are responsible for using it in line with [YouTube's Terms of Service](https://www.youtube.com/t/terms).
