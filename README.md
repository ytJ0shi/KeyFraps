<p align="center">
  <img src="Assets/KeyFraps.png" alt="KeyFraps icon" width="160">
</p>

<h1 align="center">KeyFraps</h1>

<p align="center">
  A lightweight keyboard, mouse, controller &amp; tablet input overlay for Windows, made for gameplay clips.
</p>

<p align="center">
  <a href="https://github.com/ytJ0shi/KeyFraps/releases/latest"><img src="https://img.shields.io/github/v/release/ytJ0shi/KeyFraps?label=latest" alt="Latest release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPL--3.0-blue" alt="License: GPL-3.0"></a>
</p>

---

KeyFraps shows your key presses, CPS and mouse movement as a transparent, click-through overlay on
top of your game, so they show up in recordings and clips. It runs from the system tray. The app
itself is in German.

- **Live key overlay** with optional 3D keycaps and press animation
- **Mouse circle** with smoothed movement trail and adjustable sensitivity
- **Heatmap mode** for keys and mouse that shows what you use most
- **Custom layout**: add any key or mouse button, then drag, resize and snap to a grid
- **Colors & rainbow mode**, plus PS4/PS5/Xbox controller and graphics tablet displays
- **Profiles and press statistics** per game
- **Streak mode**: hands the overlay to [Streak](https://github.com/ytJ0shi/Streak) as its own layer, so you can show or hide it in the clip editor
- **Automatic updates**

## Download

| | |
|---|---|
| **Installer** (recommended, auto-updates) | [KeyFraps-win-Setup.exe](https://github.com/ytJ0shi/KeyFraps/releases/latest/download/KeyFraps-win-Setup.exe) |
| **Portable** | [KeyFraps-win-Portable.zip](https://github.com/ytJ0shi/KeyFraps/releases/latest/download/KeyFraps-win-Portable.zip) |

The builds are not code-signed, so Windows SmartScreen may show a warning.

> **Tip:** For the overlay to appear in clips, run your game in borderless windowed mode. If it still
> doesn't show up, switch your capture software to screen/desktop capture.

## Privacy and anti-cheat

- Input is read through standard Windows APIs (`GetAsyncKeyState`, Raw Input, XInput). There are no
  hooks, no DLL injection and no input automation, and KeyFraps never opens the game process.
- For the statistics, KeyFraps counts every key press system-wide, also while the overlay is hidden. It
  stores counts per key (in total, by hour of day, weekday, profile and game), never the order of the keys.
- A debug mode ([docs/admin-mode.md](docs/admin-mode.md), German) can log input to a local file for up to
  5 minutes. It only works on PCs whose hash is compiled in, and only after a confirmation.
- Everything stays in `%AppData%\KeyFraps`. The only network access is the update check and download
  from GitHub.
- No anti-cheat vendor has approved KeyFraps. Details: [docs/anticheat-notes.md](docs/anticheat-notes.md) (German).

## Build

Requires the .NET 8 SDK on Windows.

```
dotnet run
dotnet publish -c Release -r win-x64 --self-contained true
```

Output goes to `build\`. Releases are built by the manually started
[Release workflow](.github/workflows/build.yml); raise `Version` in `KeyFraps.csproj` and add a
`CHANGELOG.md` entry first. The requirements for skin graphics are in [docs/asset-spec.md](docs/asset-spec.md).

## Feedback

Open an issue, or fill in the [feedback form](https://forms.gle/7MhNZbYrzYPLuUXE8) (no account needed).

## License

KeyFraps is free software under the [GNU General Public License v3.0](LICENSE), with an
[additional permission](LICENSE-EXCEPTION.txt) to combine it with the Ms-PL licensed SVG.NET library.
Copyright (C) 2026 ytJ0shi.

Bundled libraries and fonts keep their own licenses, see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
KeyFraps is not affiliated with Sony, Microsoft, SteelSeries, Valve or any anti-cheat vendor.
