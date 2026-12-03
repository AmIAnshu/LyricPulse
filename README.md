# LyricPulse

LyricPulse is a Windows desktop app that turns synced lyrics into animated visuals. Watch in a fullscreen stage, display lyrics in a click-through overlay, or preview the styles with a built-in demo song.

[Download for Windows](https://github.com/AmIAnshu/LyricPulse/releases/latest) · [Try the browser demo](https://lyricpulse.vercel.app) · [Report an issue](https://github.com/AmIAnshu/LyricPulse/issues)

## Install and get started

The desktop app targets Windows x64. The installer requires Windows 10 build 19041 or later.

| Download | How to start |
| --- | --- |
| Windows installer (`-setup.exe`) | Run Setup and choose an installation folder. A fresh install creates a desktop shortcut and skips the Start menu by default. Both choices are adjustable in Setup. |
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

LyricPulse checks GitHub for stable releases at startup. Manage that setting under **Settings → Updates** or select **Check for updates…** from the tray menu. After approval, an installed copy verifies the new setup download, upgrades in the current folder, and relaunches. A portable copy opens the release page so you can download and extract the new ZIP.

## Lyrics and visuals

LyricPulse detects playback through Windows Global System Media Transport Controls (GSMTC). It supports timed LRC and YRC lyrics, local LRC overrides, and translated or romanized secondary lines when available. WASAPI loopback audio drives the visualizer and reactive lighting. Settings include album-based colors, configurable Neon Rush edge lighting, reduced motion, and a high-contrast text scrim.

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

The [browser demo](https://lyricpulse.vercel.app) includes the style gallery, backdrop and edge-lighting controls, a built-in synth track, and controls for loading your own audio, artwork, and LRC file.

## Build and test locally

Use the .NET 10 SDK specified in [global.json](global.json). To build the Windows installer, also install [Inno Setup 6](https://jrsoftware.org/inno-setup/downloads).

From the repository root in PowerShell:

```powershell
dotnet build .\LyricPulse.sln -c Release -p:TreatWarningsAsErrors=true
dotnet test .\LyricPulse.sln -c Release
dotnet run --project .\src\LyricPulse.App -c Release -- --demo
```

Quit any running LyricPulse instance from the tray before launching a source build.

### Build a local installer and portable ZIP

The release script publishes the self-contained app, runs its smoke test, and produces a portable ZIP and SHA-256 checksums under `publish\`. Inno Setup uses the version-matched portable folder as its input.

```powershell
$version = '1.3.3'
.\scripts\build-windows-release.ps1 -Version $version
if ($LASTEXITCODE -ne 0) { throw 'Portable build failed.' }

$iscc = @(
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe')
) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (!$iscc) { throw 'Set $iscc to the full path of your Inno Setup 6 ISCC.exe.' }

& $iscc "/DReleaseVersion=$version" .\scripts\LyricPulse.iss
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
```

The example creates `publish\LyricPulse-v1.3.3-win-x64-setup.exe` and `publish\LyricPulse-v1.3.3-win-x64-portable.zip`. Local builds do not publish a release.

To bundle the optional semantic visual model, give the release script `-VisualAssetsPath` with a folder containing `glove-100d-q8.bin` and `glove-vocab.txt`. Setup offers the model when both files are included. Every build has the built-in visual lexicon.

## Repository layout

| Path | Responsibility |
| --- | --- |
| [LyricPulse.App](src/LyricPulse.App) | Windows host, tray, overlays, hotkeys, and updates |
| [LyricPulse.Core](src/LyricPulse.Core) | Media sessions, lyric providers and parsing, audio analysis, and settings |
| [LyricPulse.Rendering](src/LyricPulse.Rendering) | SkiaSharp renderers, shaders, typography, and motion |
| [LyricPulse.UI](src/LyricPulse.UI) | Avalonia stage, gallery, and settings |
| [web-demo](web-demo) | Browser demo and web renderers |
| [tests](tests/LyricPulse.Tests) | Automated tests for the desktop app |
| [scripts](scripts) | Windows packaging and installer configuration |

## Contribute and publish

Open a pull request against `master` with a summary of the change and how you tested it. Use a Conventional Commit message and run the Release tests before pushing. For visual changes, include a screenshot or short clip when it helps show the result.

After the pull request is merged, fetch the latest `master` and tag the release commit with an unused stable version such as `v1.3.3`.

```powershell
git fetch origin --tags
if ($LASTEXITCODE -ne 0) { throw 'Fetch failed.' }
git tag -a v1.3.3 origin/master -m "LyricPulse v1.3.3"
if ($LASTEXITCODE -ne 0) { throw 'Tag creation failed. Choose an unused version.' }
git push origin refs/tags/v1.3.3
```

The [Windows release workflow](.github/workflows/windows-release.yml) runs the tests, smoke-tests the portable build, checks the installer and uninstaller, and publishes the setup EXE, portable ZIP, and `SHA256SUMS.txt`. Follow the run in [GitHub Actions](https://github.com/AmIAnshu/LyricPulse/actions/workflows/windows-release.yml).

## Credits and license

LyricPulse is a collaboration between **[Anshu (@AmIAnshu)](https://github.com/AmIAnshu)** and **[Manya Michelle (@justaguy1337)](https://github.com/justaguy1337)**, with contributions from the [LyricPulse community](https://github.com/AmIAnshu/LyricPulse/graphs/contributors).

The project draws inspiration from [Verci](https://www.instagram.com/verci).

Distributed under the [MIT License](LICENSE).
