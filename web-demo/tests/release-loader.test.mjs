import test from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import {
  formatSizeMB,
  isAllowedDownloadUrl,
  isAllowedReleaseUrl,
  parseGitHubRelease,
  fetchLatestRelease,
} from '../src/release-loader.js';
import { buildSetupSteps } from '../src/styles-catalog.js';

const require = createRequire(import.meta.url);
const latestReleaseHandler = require('../api/latest-release.js');

const SAMPLE_RELEASE = Object.freeze({
  tag_name: 'v1.4.0',
  html_url: 'https://github.com/AmIAnshu/LyricPulse/releases/tag/v1.4.0',
  published_at: '2026-12-10T10:00:00Z',
  assets: [
    {
      name: 'LyricPulse-v1.4.0-win-x64-portable.zip',
      size: 85309921,
      browser_download_url:
        'https://github.com/AmIAnshu/LyricPulse/releases/download/v1.4.0/LyricPulse-v1.4.0-win-x64-portable.zip',
    },
    {
      name: 'LyricPulse-v1.4.0-win-x64-setup.exe',
      size: 58141396,
      browser_download_url:
        'https://github.com/AmIAnshu/LyricPulse/releases/download/v1.4.0/LyricPulse-v1.4.0-win-x64-setup.exe',
    },
    {
      name: 'SHA256SUMS.txt',
      size: 295,
      browser_download_url:
        'https://github.com/AmIAnshu/LyricPulse/releases/download/v1.4.0/SHA256SUMS.txt',
    },
  ],
});

test('formatSizeMB formats binary megabytes matching GitHub Releases', () => {
  assert.equal(formatSizeMB(58141396), '55.4 MB');
  assert.equal(formatSizeMB(85309921), '81.4 MB');
  assert.equal(formatSizeMB(0), null);
  assert.equal(formatSizeMB(-100), null);
  assert.equal(formatSizeMB(Number.NaN), null);
});

test('URL validators allow only HTTPS AmIAnshu/LyricPulse release URLs', () => {
  assert.equal(
    isAllowedDownloadUrl(
      'https://github.com/AmIAnshu/LyricPulse/releases/download/v1.4.0/LyricPulse-v1.4.0-win-x64-setup.exe'
    ),
    true
  );
  assert.equal(
    isAllowedDownloadUrl(
      'http://github.com/AmIAnshu/LyricPulse/releases/download/v1.4.0/setup.exe'
    ),
    false
  );
  assert.equal(
    isAllowedDownloadUrl(
      'https://evil.example/AmIAnshu/LyricPulse/releases/download/v1.4.0/setup.exe'
    ),
    false
  );
  assert.equal(
    isAllowedDownloadUrl(
      'https://github.com/OtherUser/LyricPulse/releases/download/v1.4.0/setup.exe'
    ),
    false
  );
  assert.equal(isAllowedDownloadUrl('javascript:alert(1)'), false);

  assert.equal(
    isAllowedReleaseUrl('https://github.com/AmIAnshu/LyricPulse/releases/tag/v1.4.0'),
    true
  );
  assert.equal(
    isAllowedReleaseUrl('https://github.com/AmIAnshu/LyricPulse/releases/latest'),
    true
  );
  assert.equal(
    isAllowedReleaseUrl('https://github.com/OtherUser/OtherRepo/releases/tag/v1.4.0'),
    false
  );
});

test('parseGitHubRelease extracts version, exe, zip, and release URL immutably', () => {
  const inputCopy = structuredClone(SAMPLE_RELEASE);
  const parsed = parseGitHubRelease(inputCopy);

  assert.deepEqual(inputCopy, SAMPLE_RELEASE);
  assert.ok(parsed);
  assert.equal(parsed.version, 'v1.4.0');
  assert.equal(
    parsed.htmlUrl,
    'https://github.com/AmIAnshu/LyricPulse/releases/tag/v1.4.0'
  );
  assert.equal(parsed.exe.name, 'LyricPulse-v1.4.0-win-x64-setup.exe');
  assert.equal(parsed.exe.sizeLabel, '55.4 MB');
  assert.equal(
    parsed.exe.url,
    'https://github.com/AmIAnshu/LyricPulse/releases/download/v1.4.0/LyricPulse-v1.4.0-win-x64-setup.exe'
  );
  assert.equal(parsed.zip.name, 'LyricPulse-v1.4.0-win-x64-portable.zip');
  assert.equal(parsed.zip.sizeLabel, '81.4 MB');
});

test('parseGitHubRelease prefers setup/installer exe and portable zip, ignoring non-Windows artifacts', () => {
  const parsed = parseGitHubRelease({
    tag_name: '2.0.0',
    html_url: 'https://github.com/AmIAnshu/LyricPulse/releases/tag/2.0.0',
    assets: [
      {
        name: 'LyricPulse-2.0.0-arm64.apk',
        size: 12000000,
        browser_download_url:
          'https://github.com/AmIAnshu/LyricPulse/releases/download/2.0.0/LyricPulse-2.0.0-arm64.apk',
      },
      {
        name: 'LyricPulse-helper.exe',
        size: 10485760,
        browser_download_url:
          'https://github.com/AmIAnshu/LyricPulse/releases/download/2.0.0/LyricPulse-helper.exe',
      },
      {
        name: 'LyricPulse-2.0.0-Installer.exe',
        size: 62914560,
        browser_download_url:
          'https://github.com/AmIAnshu/LyricPulse/releases/download/2.0.0/LyricPulse-2.0.0-Installer.exe',
      },
      {
        name: 'LyricPulse-2.0.0-Setup.exe.sha256',
        size: 96,
        browser_download_url:
          'https://github.com/AmIAnshu/LyricPulse/releases/download/2.0.0/LyricPulse-2.0.0-Setup.exe.sha256',
      },
      {
        name: 'LyricPulse-2.0.0-win-portable.zip',
        size: 73400320,
        browser_download_url:
          'https://github.com/AmIAnshu/LyricPulse/releases/download/2.0.0/LyricPulse-2.0.0-win-portable.zip',
      },
    ],
  });

  assert.ok(parsed);
  assert.equal(parsed.version, 'v2.0.0');
  assert.equal(parsed.exe.name, 'LyricPulse-2.0.0-Installer.exe');
  assert.equal(parsed.exe.sizeLabel, '60.0 MB');
  assert.equal(parsed.zip.name, 'LyricPulse-2.0.0-win-portable.zip');
  assert.equal(parsed.zip.sizeLabel, '70.0 MB');
});

test('parseGitHubRelease falls back to any valid .exe when naming changes and handles exe-only releases', () => {
  const parsed = parseGitHubRelease({
    tag_name: 'v1.5.0-beta.1',
    html_url: 'https://github.com/AmIAnshu/LyricPulse/releases/tag/v1.5.0-beta.1',
    assets: [
      {
        name: 'LyricPulse.exe',
        size: 52428800,
        browser_download_url:
          'https://github.com/AmIAnshu/LyricPulse/releases/download/v1.5.0-beta.1/LyricPulse.exe',
      },
    ],
  });

  assert.ok(parsed);
  assert.equal(parsed.version, 'v1.5.0-beta.1');
  assert.equal(parsed.exe.name, 'LyricPulse.exe');
  assert.equal(parsed.exe.sizeLabel, '50.0 MB');
  assert.equal(parsed.zip, null);
});

test('parseGitHubRelease rejects untrusted URLs and malformed version tags', () => {
  assert.equal(parseGitHubRelease(null), null);
  assert.equal(parseGitHubRelease({ tag_name: '<script>alert(1)</script>', assets: [] }), null);

  const hijacked = parseGitHubRelease({
    tag_name: 'v1.4.0',
    html_url: 'https://evil.example/release',
    assets: [
      {
        name: 'LyricPulse-v1.4.0-setup.exe',
        size: 52428800,
        browser_download_url: 'https://evil.example/malware.exe',
      },
    ],
  });
  assert.equal(hijacked, null);
});

test('fetchLatestRelease uses /api/latest-release on production and falls back to GitHub API', async () => {
  const calls = [];
  const mockFetch = async (url) => {
    calls.push(url);
    if (url === '/api/latest-release') {
      return { ok: false, status: 502, json: async () => ({}) };
    }
    return { ok: true, status: 200, json: async () => SAMPLE_RELEASE };
  };

  const result = await fetchLatestRelease({
    fetchImpl: mockFetch,
    useApiEndpoint: true,
    storage: null,
  });

  assert.deepEqual(calls, [
    '/api/latest-release',
    'https://api.github.com/repos/AmIAnshu/LyricPulse/releases/latest',
  ]);
  assert.equal(result.version, 'v1.4.0');
  assert.equal(result.exe.name, 'LyricPulse-v1.4.0-win-x64-setup.exe');
});

test('fetchLatestRelease skips /api/latest-release on localhost and reads/writes cache', async () => {
  const store = new Map();
  const mockStorage = {
    getItem: (k) => (store.has(k) ? store.get(k) : null),
    setItem: (k, v) => store.set(k, v),
  };

  let networkCount = 0;
  const mockFetch = async (url) => {
    networkCount += 1;
    assert.equal(url, 'https://api.github.com/repos/AmIAnshu/LyricPulse/releases/latest');
    return { ok: true, status: 200, json: async () => SAMPLE_RELEASE };
  };

  const first = await fetchLatestRelease({
    fetchImpl: mockFetch,
    useApiEndpoint: false,
    storage: mockStorage,
    now: 1000,
  });
  const second = await fetchLatestRelease({
    fetchImpl: mockFetch,
    useApiEndpoint: false,
    storage: mockStorage,
    now: 1000 + 60_000,
  });

  assert.equal(networkCount, 1);
  assert.equal(first.version, 'v1.4.0');
  assert.equal(second.version, 'v1.4.0');
});

test('fetchLatestRelease returns null cleanly when all network endpoints fail', async () => {
  const failingFetch = async () => {
    throw new Error('Network offline');
  };
  const result = await fetchLatestRelease({
    fetchImpl: failingFetch,
    useApiEndpoint: true,
    storage: null,
  });
  assert.equal(result, null);
});

test('buildSetupSteps injects live release filenames and sizes into step 01', () => {
  const parsed = parseGitHubRelease(SAMPLE_RELEASE);
  const steps = buildSetupSteps(parsed);

  assert.match(steps.installer[0].body, /LyricPulse-v1\.4\.0-win-x64-setup\.exe \(55\.4 MB\)/);
  assert.match(steps.portable[0].body, /LyricPulse-v1\.4\.0-win-x64-portable\.zip \(81\.4 MB\)/);

  const fallback = buildSetupSteps(null);
  assert.match(fallback.installer[0].body, /LyricPulse-v1.3.4-win-x64-setup\.exe/);
});

test('api/latest-release handler filters non-Windows assets and sets CDN cache headers', async () => {
  const originalFetch = globalThis.fetch;
  globalThis.fetch = async () => ({
    ok: true,
    status: 200,
    json: async () => SAMPLE_RELEASE,
  });

  const headers = {};
  let statusCode = 0;
  let body = null;
  const mockRes = {
    setHeader(k, v) {
      headers[k.toLowerCase()] = v;
    },
    status(code) {
      statusCode = code;
      return {
        json(payload) {
          body = payload;
          return mockRes;
        },
      };
    },
  };

  try {
    await latestReleaseHandler({ method: 'GET' }, mockRes);
    assert.equal(statusCode, 200);
    assert.match(headers['cache-control'], /s-maxage=300/);
    assert.equal(body.tag_name, 'v1.4.0');
    assert.equal(body.assets.length, 2);
    assert.equal(body.assets.some((a) => a.name.endsWith('.txt')), false);

    await latestReleaseHandler({ method: 'POST' }, mockRes);
    assert.equal(statusCode, 405);
    assert.equal(headers['cache-control'], 'no-store');
  } finally {
    globalThis.fetch = originalFetch;
  }
});

test('api/latest-release handler returns 502 with no-store on upstream error', async () => {
  const originalFetch = globalThis.fetch;
  globalThis.fetch = async () => ({ ok: false, status: 500, json: async () => ({}) });

  const headers = {};
  let statusCode = 0;
  const mockRes = {
    setHeader(k, v) {
      headers[k.toLowerCase()] = v;
    },
    status(code) {
      statusCode = code;
      return { json: () => mockRes };
    },
  };

  try {
    await latestReleaseHandler({ method: 'GET' }, mockRes);
    assert.equal(statusCode, 502);
    assert.equal(headers['cache-control'], 'no-store');
  } finally {
    globalThis.fetch = originalFetch;
  }
});
