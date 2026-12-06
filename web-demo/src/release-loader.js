export const GITHUB_OWNER = 'AmIAnshu';
export const GITHUB_REPO = 'LyricPulse';
export const GITHUB_LATEST_API = `https://api.github.com/repos/${GITHUB_OWNER}/${GITHUB_REPO}/releases/latest`;
export const VERCEL_RELEASE_API = '/api/latest-release';

const CACHE_KEY = 'lyricpulse_latest_release_v1';
const CACHE_TTL_MS = 5 * 60 * 1000;
const REQUEST_TIMEOUT_MS = 8000;
const VERSION_PATTERN = /^v?\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$/;
const DOWNLOAD_PATH_PREFIX = `/${GITHUB_OWNER}/${GITHUB_REPO}/releases/download/`;
const RELEASES_PATH_PREFIX = `/${GITHUB_OWNER}/${GITHUB_REPO}/releases/`;

export function formatSizeMB(bytes) {
  if (typeof bytes !== 'number' || !Number.isFinite(bytes) || bytes <= 0) {
    return null;
  }
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

export function isAllowedDownloadUrl(rawUrl) {
  if (typeof rawUrl !== 'string' || !rawUrl) return false;
  try {
    const parsed = new URL(rawUrl);
    return (
      parsed.protocol === 'https:' &&
      parsed.hostname === 'github.com' &&
      parsed.pathname.startsWith(DOWNLOAD_PATH_PREFIX)
    );
  } catch {
    return false;
  }
}

export function isAllowedReleaseUrl(rawUrl) {
  if (typeof rawUrl !== 'string' || !rawUrl) return false;
  try {
    const parsed = new URL(rawUrl);
    return (
      parsed.protocol === 'https:' &&
      parsed.hostname === 'github.com' &&
      parsed.pathname.startsWith(RELEASES_PATH_PREFIX)
    );
  } catch {
    return false;
  }
}

function normalizeVersion(tagName) {
  if (typeof tagName !== 'string') return null;
  const trimmed = tagName.trim();
  if (!VERSION_PATTERN.test(trimmed)) return null;
  return trimmed.startsWith('v') ? trimmed : `v${trimmed}`;
}

function scoreExeAsset(nameLower) {
  if (!nameLower.endsWith('.exe')) return -1;
  let score = 10;
  if (nameLower.includes('setup') || nameLower.includes('installer')) score += 50;
  if (nameLower.includes('x64') || nameLower.includes('win64') || nameLower.includes('amd64')) score += 20;
  if (nameLower.includes('win')) score += 10;
  if (nameLower.includes('lyricpulse')) score += 5;
  return score;
}

function scoreZipAsset(nameLower) {
  if (!nameLower.endsWith('.zip')) return -1;
  let score = 10;
  if (nameLower.includes('portable')) score += 50;
  if (nameLower.includes('x64') || nameLower.includes('win64') || nameLower.includes('amd64')) score += 20;
  if (nameLower.includes('win')) score += 10;
  if (nameLower.includes('lyricpulse')) score += 5;
  return score;
}

function pickBestAsset(assets, scoreFn) {
  let best = null;
  let bestScore = -1;

  for (const item of assets) {
    if (!item || typeof item !== 'object') continue;
    const name = typeof item.name === 'string' ? item.name.trim() : '';
    const url = typeof item.browser_download_url === 'string' ? item.browser_download_url : '';
    const sizeLabel = formatSizeMB(item.size);
    if (!name || !sizeLabel || !isAllowedDownloadUrl(url)) continue;

    const score = scoreFn(name.toLowerCase());
    if (score > bestScore) {
      bestScore = score;
      best = Object.freeze({
        name,
        size: item.size,
        sizeLabel,
        url,
      });
    }
  }

  return best;
}

export function parseGitHubRelease(payload) {
  if (!payload || typeof payload !== 'object') return null;

  const version = normalizeVersion(payload.tag_name);
  if (!version) return null;

  const assets = Array.isArray(payload.assets) ? payload.assets : [];
  const exe = pickBestAsset(assets, scoreExeAsset);
  const zip = pickBestAsset(assets, scoreZipAsset);

  if (!exe && !zip) return null;

  const htmlUrl = isAllowedReleaseUrl(payload.html_url)
    ? payload.html_url
    : `https://github.com/${GITHUB_OWNER}/${GITHUB_REPO}/releases/latest`;

  const publishedAt = typeof payload.published_at === 'string' ? payload.published_at : null;

  return Object.freeze({
    version,
    htmlUrl,
    publishedAt,
    exe,
    zip,
  });
}

function readCachedRelease(storage, now) {
  if (!storage) return null;
  try {
    const raw = storage.getItem(CACHE_KEY);
    if (!raw) return null;
    const parsed = JSON.parse(raw);
    if (!parsed || typeof parsed.savedAt !== 'number' || now - parsed.savedAt > CACHE_TTL_MS) {
      return null;
    }
    return parseGitHubRelease(parsed.payload);
  } catch {
    return null;
  }
}

function writeCachedRelease(storage, payload, now) {
  if (!storage) return;
  try {
    storage.setItem(CACHE_KEY, JSON.stringify({ savedAt: now, payload }));
  } catch {
    // Ignore private browsing / quota storage failures
  }
}

async function fetchJsonWithTimeout(fetchImpl, url, headers) {
  const controller = typeof AbortController === 'function' ? new AbortController() : null;
  const timer = controller ? setTimeout(() => controller.abort(), REQUEST_TIMEOUT_MS) : null;
  try {
    const response = await fetchImpl(url, {
      headers,
      signal: controller?.signal,
    });
    if (!response || !response.ok) return null;
    return await response.json();
  } catch {
    return null;
  } finally {
    if (timer) clearTimeout(timer);
  }
}

function shouldUseApiEndpoint() {
  if (typeof window === 'undefined' || !window.location) return false;
  const { protocol, hostname } = window.location;
  if (protocol !== 'http:' && protocol !== 'https:') return false;
  return hostname !== 'localhost' && hostname !== '127.0.0.1' && hostname !== '[::1]';
}

export async function fetchLatestRelease(options = {}) {
  const fetchImpl = options.fetchImpl ?? globalThis.fetch;
  if (typeof fetchImpl !== 'function') return null;

  const now = options.now ?? Date.now();
  const storage =
    options.storage !== undefined
      ? options.storage
      : typeof window !== 'undefined'
        ? window.sessionStorage
        : null;

  const cached = readCachedRelease(storage, now);
  if (cached) return cached;

  const useApiEndpoint = options.useApiEndpoint ?? shouldUseApiEndpoint();
  const endpoints = useApiEndpoint
    ? [
        { url: VERCEL_RELEASE_API, headers: { Accept: 'application/json' } },
        { url: GITHUB_LATEST_API, headers: { Accept: 'application/vnd.github+json' } },
      ]
    : [{ url: GITHUB_LATEST_API, headers: { Accept: 'application/vnd.github+json' } }];

  for (const endpoint of endpoints) {
    const payload = await fetchJsonWithTimeout(fetchImpl, endpoint.url, endpoint.headers);
    const release = parseGitHubRelease(payload);
    if (release) {
      writeCachedRelease(storage, payload, now);
      return release;
    }
  }

  return null;
}
