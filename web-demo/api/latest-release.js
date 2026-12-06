const GITHUB_OWNER = 'AmIAnshu';
const GITHUB_REPO = 'LyricPulse';
const GITHUB_LATEST_URL = `https://api.github.com/repos/${GITHUB_OWNER}/${GITHUB_REPO}/releases/latest`;
const DOWNLOAD_PREFIX = `/${GITHUB_OWNER}/${GITHUB_REPO}/releases/download/`;
const RELEASES_PREFIX = `/${GITHUB_OWNER}/${GITHUB_REPO}/releases/`;
const VERSION_PATTERN = /^v?\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$/;

function isValidGithubUrl(rawUrl, prefix) {
  if (typeof rawUrl !== 'string' || !rawUrl) return false;
  try {
    const u = new URL(rawUrl);
    return u.protocol === 'https:' && u.hostname === 'github.com' && u.pathname.startsWith(prefix);
  } catch {
    return false;
  }
}

module.exports = async function handler(req, res) {
  if (req.method !== 'GET' && req.method !== 'HEAD') {
    res.setHeader('Allow', 'GET, HEAD');
    res.setHeader('Cache-Control', 'no-store');
    return res.status(405).json({ error: 'Method not allowed' });
  }

  const headers = {
    Accept: 'application/vnd.github+json',
    'X-GitHub-Api-Version': '2022-11-28',
    'User-Agent': 'LyricPulse-Website/1.0',
  };

  if (process.env.GITHUB_TOKEN) {
    headers.Authorization = `Bearer ${process.env.GITHUB_TOKEN}`;
  }

  const controller = new AbortController();
  const timeout = setTimeout(() => controller.abort(), 8000);

  try {
    const upstream = await fetch(GITHUB_LATEST_URL, {
      headers,
      signal: controller.signal,
    });

    if (!upstream.ok) {
      res.setHeader('Cache-Control', 'no-store');
      return res.status(502).json({ error: 'Unable to fetch latest GitHub release' });
    }

    const data = await upstream.json();
    const tagName = typeof data.tag_name === 'string' ? data.tag_name.trim() : '';
    if (!VERSION_PATTERN.test(tagName)) {
      res.setHeader('Cache-Control', 'no-store');
      return res.status(502).json({ error: 'Invalid release version format' });
    }

    const htmlUrl = isValidGithubUrl(data.html_url, RELEASES_PREFIX)
      ? data.html_url
      : `https://github.com/${GITHUB_OWNER}/${GITHUB_REPO}/releases/latest`;

    const rawAssets = Array.isArray(data.assets) ? data.assets : [];
    const assets = rawAssets
      .filter((asset) => {
        if (!asset || typeof asset !== 'object') return false;
        const name = typeof asset.name === 'string' ? asset.name.trim().toLowerCase() : '';
        if (!name.endsWith('.exe') && !name.endsWith('.zip')) return false;
        if (typeof asset.size !== 'number' || !Number.isFinite(asset.size) || asset.size <= 0) return false;
        return isValidGithubUrl(asset.browser_download_url, DOWNLOAD_PREFIX);
      })
      .map((asset) => ({
        name: asset.name.trim(),
        size: asset.size,
        browser_download_url: asset.browser_download_url,
      }));

    if (!assets.length) {
      res.setHeader('Cache-Control', 'no-store');
      return res.status(502).json({ error: 'No Windows release binaries found' });
    }

    res.setHeader('Content-Type', 'application/json; charset=utf-8');
    res.setHeader('Cache-Control', 'public, s-maxage=300, stale-while-revalidate=3600');
    return res.status(200).json({
      tag_name: tagName,
      html_url: htmlUrl,
      published_at: typeof data.published_at === 'string' ? data.published_at : null,
      assets,
    });
  } catch {
    res.setHeader('Cache-Control', 'no-store');
    return res.status(502).json({ error: 'GitHub release lookup failed' });
  } finally {
    clearTimeout(timeout);
  }
};
