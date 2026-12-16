// The latest release, read from GitHub when the site is built, so the download button
// always points at the current Windows ZIP. If GitHub cannot be reached, the button
// falls back to the releases page.

const repo = 'Dirnei/brim';
const releasesPage = `https://github.com/${repo}/releases/latest`;

export interface Release {
  version: string | null;
  url: string;
  sizeMb: number | null;
  date: Date | null;
}

interface GitHubAsset {
  name: string;
  size: number;
  browser_download_url: string;
}

export async function latestRelease(): Promise<Release> {
  const fallback: Release = { version: null, url: releasesPage, sizeMb: null, date: null };
  const headers: Record<string, string> = { Accept: 'application/vnd.github+json' };
  const token = process.env.GITHUB_TOKEN;
  if (token) headers.Authorization = `Bearer ${token}`;

  try {
    const response = await fetch(`https://api.github.com/repos/${repo}/releases/latest`, { headers });
    if (!response.ok) {
      console.warn(`Latest release not available (${response.status}); linking the releases page.`);
      return fallback;
    }
    const release = await response.json();
    const zip = (release.assets as GitHubAsset[]).find((a) => /-win-x64\.zip$/.test(a.name));
    return {
      version: String(release.tag_name).replace(/^v/, ''),
      url: zip?.browser_download_url ?? release.html_url,
      sizeMb: zip ? Math.round(zip.size / 1024 / 1024) : null,
      date: release.published_at ? new Date(release.published_at) : null,
    };
  } catch (error) {
    console.warn(`Latest release not available (${error}); linking the releases page.`);
    return fallback;
  }
}
