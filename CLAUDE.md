# CLAUDE.md — LyricPulse Project & Session Handoff

Memory and architecture guide for **Claude Code** continuing work on **LyricPulse** (`C:\Users\Anshu\Desktop\LyricPulse`, remote `https://github.com/AmIAnshu/LyricPulse.git`).

---

## 1. Repository & Ownership

- **Maintainers / Contributors**: `AmIAnshu` (`https://github.com/AmIAnshu`) and `justaguy1337` (`https://github.com/justaguy1337`, contributed Windows `.exe` Inno Setup installer & `v1.3.3`/`v1.3.4` release improvements via PRs `#20` and `#21`). Both MUST stay credited in the website footer.
- **Desktop App Stack**: `.NET 10` (`net10.0-windows10.0.26100.0`, SDK `10.0.404` pinned in `global.json`), `Avalonia 11.3.23` (`FluentTheme`), `SkiaSharp 3.119.4`, `HarfBuzzSharp 8.3.1.5`, `Microsoft.Windows.CsWinRT 2.3.1`, `xUnit v3` (`LyricPulse.sln`).
- **Website Stack (`web-demo/`)**: Vanilla HTML + CSS + ES modules + 2D Retina Canvas + Vercel serverless API (`https://lyricpulse.vercel.app/`, linked in `web-demo/.vercel/project.json`).
- **Latest GitHub Release (as of 2026-12-06)**: `v1.3.4` (`LyricPulse-v1.3.4-win-x64-setup.exe`, `LyricPulse-v1.3.4-win-x64-portable.zip`, `SHA256SUMS.txt`).
- **Separate Halted Android Project**: `C:\Users\Anshu\.gemini\antigravity\scratch\LyricPulse-Mobile\` (Kotlin + Jetpack Compose Android app) is **strictly isolated and paused**. NEVER mix Android code into this repo or add `.apk` / Android links to the website.

---

## 2. Current Working Tree & Uncommitted State

`master` equals `origin/master` at `a4ec142`, **with uncommitted changes in `web-demo/` that are ALREADY deployed live to `https://lyricpulse.vercel.app/`**:
- Modified: `web-demo/index.html`, `web-demo/styles.css`, `web-demo/favicon.svg`, `web-demo/vercel.json`, `web-demo/src/app.js`
- Deleted: `web-demo/src/audio-engine.js`, `web-demo/src/demo-data.js`, `web-demo/src/renderers.js` (old interactive web studio removed in favor of a clean Windows download + signature animation site)
- Added (untracked): `web-demo/api/latest-release.js`, `web-demo/src/release-loader.js`, `web-demo/src/styles-catalog.js`, `web-demo/tests/release-loader.test.mjs`, `web-demo/.vercelignore`
- Note: Static HTML/fallback text still shows `v1.3.3` on first paint before JS immediately hydrates to the latest GitHub release (`v1.3.4` live now). Consider updating fallback defaults when committing/pushing `web-demo/`.

---

## 3. Architecture Map

| Path | Role |
|---|---|
| `src/LyricPulse.Core/` | GSMTC media tracking, `MonotonicPlaybackClock`, `AudioSpectrumAnalyzer` (WASAPI FFT telemetry), LRCLIB/NetEase bounded HTTP clients (2 MB cap, TLS 1.2+, redirects off), LRC parser, GloVe quantized lexicon, `AppSettings`, `SafeFileGuard` |
| `src/LyricPulse.Rendering/` | SkiaSharp/ANGLE GPU pipeline (`LyricCanvasControl`, `OffscreenSurfacePool`, `FrameBudgetTelemetry`), SkSL shaders, OKLCH album color extraction, `AudioVisualizerRenderer`, `EdgeGlowRenderer` (revolving Neon Rush), `LyricStyleRouter` + 11 styles (`Fisheye`, `FisheyeVisual`, `Codestyle`, `CodestyleVisual`, `VisualStack`, `Constellation`, `SpidersWeb`, `NodeLine`, `KineticWall`, `Messages`, `VinylGroove`/Glass Stage) |
| `src/LyricPulse.UI/` | Avalonia UI (`StageWindow`, `StyleCatalog`), `x:DataType` compiled bindings, `{DynamicResource}` brushes (see `design-system/lyricpulse/MASTER.md`) |
| `src/LyricPulse.App/` | Entrypoint (`Program.cs`), Win32 click-through overlay & `Win32Native` (`DllImportSearchPath.System32`), `WasapiLoopbackAudioProvider`, tray (`TrayController`), `--smoke-test` (`SmokeTestRunner`), `app.manifest` (`asInvoker`) |
| `tests/LyricPulse.Tests/` | xUnit v3 + AwesomeAssertions + NSubstitute (including security regression & Win11 platform tests) |
| `scripts/build-windows-release.ps1` | Non-self-extracting `win-x64` portable Release packager, optional `signtool` Authenticode hook, `--smoke-test`, `.zip` & `SHA256SUMS.txt` |
| `web-demo/api/latest-release.js` | Vercel serverless endpoint proxying GitHub `releases/latest` with `s-maxage=300, stale-while-revalidate=3600`, filtering to validated `.exe`/`.zip` assets (optional `GITHUB_TOKEN` env var) |
| `web-demo/src/release-loader.js` | Production `/api/latest-release` + GitHub API fallback (`localhost` goes direct to GitHub), 5-min `sessionStorage` cache (`lyricpulse_latest_release_v1`), strict URL/semver/size validation |
| `web-demo/src/app.js` | Floating margin canvas (`#bgCanvas`), custom 60fps **Living Pulse Wave** hero canvas (`#lyricStageCanvas`) + `#stagePlayToggle`, download button morph + toast, sliding `clip-path` setup tabs, FAQ accordion, scroll-spy, passive scroll-progress bar |
| `web-demo/tests/release-loader.test.mjs` | Node test suite (`node:test`) covering release parsing, asset scoring, URL validation, caching, and API handler (`12/12` passing); excluded from Vercel via `web-demo/.vercelignore` |

---

## 4. Locked User Decisions (Do Not Reverse)

### Website (`web-demo/` / `https://lyricpulse.vercel.app/`)
1. **Theme**: Pure `#000000` black background, crisp `#ffffff` white typography (`DM Sans` + `JetBrains Mono`), cobalt blue fillers (`#1d4ed8` / `#2563eb` / `#3b82f6` / `#60a5fa`), and subtle low-opacity floating margin elements (`#bgCanvas`).
2. **Hero Signature Animation ("Living Pulse Wave")**: User explicitly chose this over an inline 11-style catalog and over Verci-style iMessage chat bubbles. Keep `#lyricStageCanvas` as the custom beat-reactive cobalt spline wave with playhead orb, node ripples, alternating words above/below the wave, timecode/track, WASAPI meter, and Pause/Play control (`#stagePlayToggle`).
3. **Explicitly Removed Elements (DO NOT re-add)**:
   - Zero background photos / vinyl turntable images (`0` `<img>` tags).
   - Zero `.apk` / Android download links or mentions.
   - Zero inline 11-style catalog, `All 11 styles` button, `#styleDialog` modal, or `"Showing Messages style..."` footnote.
   - Zero hero metadata line below the primary hero download button.
   - Zero `SHA256SUMS.txt` link in the Portable card and zero `Verify SHA-256` / `Get-FileHash` strip.
4. **Auto-Updated Releases**: Always keep download buttons, filenames, sizes, release notes URL, and Setup step `01` driven dynamically from `release-loader.js` + `/api/latest-release`.

### Desktop App (`src/`)
- **Anti-Threat / Defender Packaging**: Keep `PublishSingleFile=false` and `IncludeNativeLibrariesForSelfExtract=false` in `scripts/build-windows-release.ps1` (avoids `%TEMP%\.net\` dropper heuristics) and keep `[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]` on P/Invokes in `Win32Native.cs`.
- **Skia GPU Text Safety**: Project 3D coordinates in C# (`Project3DPoint`) and pass only affine matrices to `SKCanvas` to avoid GPU glyph-atlas corruption in `KineticWallStyleRenderer` and `VinylGrooveStyleRenderer`.
- **Stage Polish**: Neon Rush uses pitch-black `#000000` canvas; Beat Drop was removed (`8bed1ce`); Hindi/Devanagari + Hinglish + English semantic word visuals are supported; Glass Stage stays free of `"Spotify"` pill branding or stray top accent lines.
- **Git CI Guard**: `.planning/` and `graphify-out/` MUST remain gitignored and untracked (enforced by `.github/workflows/security-and-test.yml`).

---

## 5. Non-Negotiable Constraints & Gotchas

- **Strict CSP (`web-demo/vercel.json`)**:
  `default-src 'self'; script-src 'self'; style-src 'self' https://fonts.googleapis.com; font-src 'self' https://fonts.gstatic.com; img-src 'self' blob: data:; media-src 'self' blob:; connect-src 'self' https://api.github.com; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'`
  - **NEVER** add inline `<script>`, `<style>`, HTML `style="..."` attributes, or `innerHTML`/`outerHTML`.
- **Impeccable & Motion Gotchas**:
  - Do **NOT** use CSS `animation-timeline: scroll(root block)` on `.scroll-progress-bar` — Chromium keeps it `running` at idle and fails `impeccable motion-capture` rest detection. Keep passive `scroll` listener + WAAPI (`duration: 0, fill: 'forwards'`).
  - Keep `.dl-sheen, .dl-arrow-in { display: none; }` under `@media (prefers-reduced-motion: reduce)`.
  - Maintain `>= 12px` padding inside bordered cards/containers and avoid nested bordered cards.
- **Windows Static Preview Server Gotcha**: Always resolve paths with `path.resolve(root, rel)` in custom Node servers on Windows (forward-slash prefix checks fail against backslash `path.join` paths).

---

## 6. Essential Commands

```powershell
# Desktop: build, test (warnings as errors), and check NuGet vulnerabilities
dotnet test LyricPulse.sln -c Release -p:TreatWarningsAsErrors=true
dotnet list LyricPulse.sln package --vulnerable --include-transitive

# Desktop: build portable non-self-extracting release + run --smoke-test
.\scripts\build-windows-release.ps1 -Version 1.3.4

# Website: run release-loader unit tests (12 tests)
node --test web-demo/tests/release-loader.test.mjs

# Website: deploy to Vercel production (must run inside web-demo/)
cd web-demo
npx --yes vercel@latest --prod --yes

# Website: design & anti-pattern audit (if impeccable CLI is installed)
& "C:\Users\Anshu\.gemini\config\skills\impeccable\scripts\impeccable.cmd" detect https://lyricpulse.vercel.app/
```

---

## 7. Suggested Next Actions in Claude Code

1. Review `git status` and `git diff` across `web-demo/` (optionally bump static fallback text from `v1.3.3` to `v1.3.4` in `web-demo/index.html` and `web-demo/src/styles-catalog.js`), then commit and push the completed website changes to `master`.
2. Review open Dependabot PRs (`#24`–`#27` Avalonia, `#31`–`#33` HarfBuzz/SkiaSharp/RateLimiting) before bumping versions in `Directory.Packages.props`.
3. Only resume `C:\Users\Anshu\.gemini\antigravity\scratch\LyricPulse-Mobile\` if explicitly requested by the user.
