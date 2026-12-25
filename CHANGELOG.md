# Changelog

## Unreleased

- Any installed browser based on Chromium can play the music, such as Opera, Opera GX and Vivaldi, and not only a fixed list
- Firefox and those based on it, such as Zen, LibreWolf and Waterfox, can play the music too, without opening any window
- Choose the browser in **Settings → General → Browser** or with `ytm browser`. By default it is your default browser, or else the one you were already using
- On Windows, Opera GX opens without its logo, and Opera no longer keeps the keyboard after opening the music from a terminal
- Fixed Vivaldi staying on a blank page when the music opens
- On Windows, Chromium no longer shares its profile with Chrome, so you may have to sign in again there
- Without a supported browser, the app says which ones it needs instead of failing

## 2.0.0 - 2026-12-23

- Edit the queue: in the island, drag a song to reorder it or remove it with the cross; in the terminal player, `x` removes it and `Shift+↑` / `Shift+↓` move it
- Ready-made downloads for Windows, Linux and macOS, so there is nothing to build
- Opening `ytmw.exe` with a double click opens the island
- The terminal player now runs on Linux and, still experimental, on macOS. The floating island is only for Windows for now
- Everything specific to YouTube Music is now in one place, `src/Provider.cs` and `src/providers`, so other services can be added later

## 1.3.0 - 2026-12-23

- The hidden browser no longer uses the GPU: about 80 to 100 MB less memory, with the same CPU use
- After 10 minutes paused, the island closes the browser and only the island stays in memory (about 20 MB). Playing again takes a few seconds and brings back the song, the position, the queue and the repeat mode. You can turn it off in **Settings → General → Free memory when paused**
- Fixed ads showing as paused

## 1.2.0 - 2026-12-23

- Sign out: `ytm logout`, the `o` key in the terminal player, or **Settings → Account** in the island. It removes the session from this PC and keeps your settings
- Sign in from the island, without going to the terminal
- The island shows which account is signed in

## 1.1.0 - 2026-12-22

- Language setting: automatic, English or Spanish. It applies at once to the island and the terminal, also with `ytm language auto | en | es`
- Fixed a terminal message that was always in Spanish

## 1.0.0 - 2026-12-22

First public release.

- Terminal player with search, playlists, liked songs and queue
- Floating island with search, playlists, queue and time-synced lyrics
- Game mode, click-through, sleep timer, song radio and add to playlist
- Themes, accent colors, adjustable size, position and opacity
- Configurable global shortcuts
- English and Spanish interface
