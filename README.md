# LyricPulse

LyricPulse is a Windows desktop app that turns synced lyrics into animated visuals. Watch in a fullscreen stage, display lyrics in a click-through overlay, or preview the styles with a built-in demo song.

[Download for Windows](https://github.com/AmIAnshu/LyricPulse/releases/latest) · [Try the browser demo](https://lyricpulse.vercel.app) · [Report an issue](https://github.com/AmIAnshu/LyricPulse/issues)

## Install and get started

The desktop app targets Windows x64. The installer requires Windows 10 build 19041 or later.

| Download | How to start |
| --- | --- |
| Windows installer (`-setup.exe`) | Run Setup and choose an installation folder. |
| Portable ZIP (`-portable.zip`) | Extract the entire ZIP to a folder, then run `LyricPulse.App.exe` from that folder. |

Both release packages include the .NET 10 runtime. To remove an installed copy, use **Settings → Apps → Installed apps** in Windows.

1. Open LyricPulse and play a song in a player that exposes a Windows media session, such as Spotify or Apple Music.
2. Pick a style in the stage gallery or from the tray menu. Toggle **Desktop Overlay** to show lyrics over other apps.
3. Use **Demo** to preview all styles with the built-in *Neon Horizon* track.

| Shortcut | Action |
| --- | --- |
| **F11** | Toggle fullscreen stage |
| **Ctrl+,** | Open or close Settings |
| **Esc** | Dismiss open stage controls or leave fullscreen |

For browser playback or additional media apps, try **Follow All Media Players** in Settings. If the lyrics run early or late, open the now-playing controls and adjust the timing offset for that song.

### Updates

Manage automatic update checks under **Settings → Updates** or check manually from the tray menu. Installed copies update in place. For a portable copy, download and extract the new ZIP.

## Lyrics and visuals

LyricPulse supports timed LRC and YRC lyrics, local LRC overrides, and translations or romanization when available. The visualizer and edge lighting react to audio. Settings include album-based colors, reduced motion, and high-contrast text.

| Style | What it does |
| --- | --- |
| Fisheye | Animates a stack of words through a spherical lens. |
| Fisheye Visual | Adds semantic icons to the lens effect. |
| Codestyle | Types lyrics into a syntax-highlighted code display. |
| Codestyle Visual | Adds inline icons to the code display. |
| Visual Stack | Pairs kinetic words with semantic visuals in a vertical stack. |
| Constellation | Connects words with glowing lines and points. |
| Spider's Web | Fans lyrics outward across a geometric web. |
| Node Line | Reveals lyrics as nodes along a moving line. |
| Kinetic Wall | Places words on a perspective wall with animated depth. |
| Messages | Reveals timed lyrics as a conversation with sender and reply bubbles and typing indicators. |
| Glass Stage | Pairs album art, playback controls, and scrolling lyrics. |
| Lyric Flow | Pulls one word at a time into focus, with lens pulses on replies and pauses. |
| Lyric Flow Visual | Adds lyric-matched icons to Lyric Flow. |

## Build and test locally

Use the .NET 10 SDK specified in [global.json](global.json).

From the repository root in PowerShell:

```powershell
dotnet build .\LyricPulse.sln -c Release -p:TreatWarningsAsErrors=true
dotnet test .\LyricPulse.sln -c Release
dotnet run --project .\src\LyricPulse.App -c Release -- --demo
```

Quit any running LyricPulse instance from the tray before launching a source build.

For Windows packaging, see the [build script](scripts/build-windows-release.ps1) and [release workflow](.github/workflows/windows-release.yml).

## Credits and license

LyricPulse is a collaboration between **[Anshu (@AmIAnshu)](https://github.com/AmIAnshu)** and **[Manya Michelle (@justaguy1337)](https://github.com/justaguy1337)**, with contributions from the [LyricPulse community](https://github.com/AmIAnshu/LyricPulse/graphs/contributors).

Distributed under the [MIT License](LICENSE).
