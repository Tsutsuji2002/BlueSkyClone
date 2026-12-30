import { API_BASE_URL } from '../constants';

export interface BandcampEmbedResult {
    embedUrl: string;
    type: 'album' | 'track';
    id: string;
    title?: string;
    description?: string;
    image?: string;
}

const embedCache = new Map<string, BandcampEmbedResult | null>();

/**
 * Returns true if the URL is a standard Bandcamp track or album page.
 */
export function isBandcampUrl(rawUrl?: string | null): boolean {
    if (!rawUrl) return false;
    try {
        const parsed = new URL(rawUrl.trim());
        if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') return false;
        const host = parsed.hostname.toLowerCase();
        if (!host.endsWith('.bandcamp.com') && host !== 'bandcamp.com') return false;
        const path = parsed.pathname.toLowerCase();
        return path.includes('/track/') || path.includes('/album/');
    } catch {
        return false;
    }
}

/**
 * Constructs a sanitized Bandcamp EmbeddedPlayer iframe URL matched to light/dark mode.
 */
export function buildBandcampEmbedUrl(type: 'album' | 'track', id: string, darkMode: boolean): string | null {
    if ((type !== 'album' && type !== 'track') || !/^\d+$/.test(id)) {
        return null;
    }
    const bgcol = darkMode ? '16181c' : 'ffffff';
    const linkcol = darkMode ? '3b82f6' : '006aff';
    return `https://bandcamp.com/EmbeddedPlayer/${type}=${id}/size=large/bgcol=${bgcol}/linkcol=${linkcol}/tracklist=false/artwork=small/transparent=true/`;
}

/**
 * Resolves a Bandcamp track/album URL via the backend API (cached in-memory per session).
 */
export async function fetchBandcampEmbed(url: string): Promise<BandcampEmbedResult | null> {
    if (embedCache.has(url)) {
        return embedCache.get(url) ?? null;
    }

    try {
        const res = await fetch(
            `${API_BASE_URL}/media/bandcamp-embed?url=${encodeURIComponent(url)}`,
            { credentials: 'include' }
        );
        if (!res.ok) {
            embedCache.set(url, null);
            return null;
        }
        const data = (await res.json()) as BandcampEmbedResult;
        if (
            !data ||
            (data.type !== 'album' && data.type !== 'track') ||
            !/^\d+$/.test(data.id)
        ) {
            embedCache.set(url, null);
            return null;
        }
        embedCache.set(url, data);
        return data;
    } catch {
        return null;
    }
}
