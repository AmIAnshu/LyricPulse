const DEFAULT_EXE_NAME = 'LyricPulse-v1.3.4-win-x64-setup.exe';
const DEFAULT_EXE_SIZE = '55.4 MB';
const DEFAULT_ZIP_NAME = 'LyricPulse-v1.3.4-win-x64-portable.zip';
const DEFAULT_ZIP_SIZE = '81.4 MB';

export function buildSetupSteps(release = null) {
  const exeName = release?.exe?.name || DEFAULT_EXE_NAME;
  const exeSize = release?.exe?.sizeLabel || DEFAULT_EXE_SIZE;
  const zipName = release?.zip?.name || DEFAULT_ZIP_NAME;
  const zipSize = release?.zip?.sizeLabel || DEFAULT_ZIP_SIZE;

  return {
    installer: [
      {
        code: '01',
        title: 'Download the Windows .exe installer',
        body: `Get ${exeName} (${exeSize}) directly from the latest GitHub release.`,
      },
      {
        code: '02',
        title: 'Run guided setup',
        body: 'Installs in seconds with a Start Menu shortcut and clean uninstaller. Everything is bundled inside, so no .NET install is required.',
      },
      {
        code: '03',
        title: 'Start playing music',
        body: 'Open Spotify, YouTube Music, Apple Music, or any browser tab. LyricPulse reads Windows GSMTC playback and WASAPI audio automatically.',
      },
      {
        code: '04',
        title: 'Choose a style and float it',
        body: 'Pick any of the 11 renderers, adjust font or album backdrop, or toggle click-through overlay with a single hotkey.',
      },
    ],
    portable: [
      {
        code: '01',
        title: 'Download the portable archive',
        body: `Get ${zipName} (${zipSize}) straight from the latest GitHub release.`,
      },
      {
        code: '02',
        title: 'Extract to any folder',
        body: 'Unzip anywhere on your drive or USB stick. LyricPulse writes zero registry keys and keeps preferences next to the executable.',
      },
      {
        code: '03',
        title: 'Launch LyricPulse.exe',
        body: 'Play a song in Spotify, YouTube Music, Apple Music, or your browser for immediate word-by-word desktop sync.',
      },
      {
        code: '04',
        title: 'Pin over games, editors, or OBS',
        body: 'Switch among all 11 styles, enable Win32 click-through, or open chroma-key broadcast mode for streams.',
      },
    ],
  };
}

export const SETUP_STEPS = buildSetupSteps();
