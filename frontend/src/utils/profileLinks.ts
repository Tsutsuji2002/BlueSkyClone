import { ProfileLink } from '../types';

export const MAX_PROFILE_LINKS = 10;
export const MAX_PROFILE_LINK_TITLE_LENGTH = 64;

/**
 * Validates and normalizes an external URL for safe rendering.
 * Only allows http: and https: protocols to prevent XSS (e.g. javascript:).
 */
export const normalizeSafeHttpUrl = (rawUrl?: string | null): string | null => {
    if (!rawUrl) return null;
    const trimmed = rawUrl.trim();
    if (!trimmed) return null;

    const candidate = /^https?:\/\//i.test(trimmed) ? trimmed : `https://${trimmed}`;
    try {
        const parsed = new URL(candidate);
        if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') {
            return null;
        }
        return parsed.toString();
    } catch {
        return null;
    }
};

/**
 * Checks if a link belongs to a supported creator-monetization platform
 * (Patreon or Ko-fi), which Bluesky highlights as prominent green buttons.
 */
export const getCreatorSupportPlatform = (rawUrl?: string | null): 'patreon' | 'kofi' | null => {
    const safeUrl = normalizeSafeHttpUrl(rawUrl);
    if (!safeUrl) return null;

    try {
        const host = new URL(safeUrl).hostname.toLowerCase();
        if (host === 'patreon.com' || host.endsWith('.patreon.com')) {
            return 'patreon';
        }
        if (host === 'ko-fi.com' || host.endsWith('.ko-fi.com')) {
            return 'kofi';
        }
        return null;
    } catch {
        return null;
    }
};

/**
 * Returns the display label for a profile link: custom title if provided,
 * otherwise a clean host/path representation without protocol or leading www.
 */
export const getProfileLinkLabel = (link: ProfileLink): string => {
    const customTitle = link.title?.trim();
    if (customTitle) {
        return customTitle;
    }

    const safeUrl = normalizeSafeHttpUrl(link.url);
    if (!safeUrl) {
        return link.url;
    }

    try {
        const parsed = new URL(safeUrl);
        const host = parsed.hostname.replace(/^www\./i, '');
        const path = parsed.pathname === '/' ? '' : parsed.pathname.replace(/\/+$/, '');
        return `${host}${path}`;
    } catch {
        return link.url;
    }
};

/**
 * Returns the clean destination domain (e.g. "bskyclone.site") for the hover preview tooltip.
 */
export const getProfileLinkPreviewDomain = (rawUrl?: string | null): string => {
    const safeUrl = normalizeSafeHttpUrl(rawUrl);
    if (!safeUrl) {
        return rawUrl?.trim() || '';
    }

    try {
        const parsed = new URL(safeUrl);
        return parsed.hostname.replace(/^www\./i, '');
    } catch {
        return safeUrl;
    }
};
