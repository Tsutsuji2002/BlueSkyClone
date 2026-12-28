import { ActorStatus } from '../types';
import { normalizeSafeHttpUrl } from './profileLinks';

export const LIVE_STATUS_TYPE = 'app.bsky.actor.status#live';

/**
 * Returns true if the actor status represents an active, non-expired live broadcast.
 */
export function isActorLive(status?: ActorStatus | null): boolean {
    if (!status) return false;
    if (status.status !== LIVE_STATUS_TYPE) return false;
    if (status.isActive === false) return false;

    if (status.expiresAt) {
        const expiresMs = Date.parse(status.expiresAt);
        if (!Number.isNaN(expiresMs) && expiresMs <= Date.now()) {
            return false;
        }
    }
    return true;
}

/**
 * Returns a validated http/https URL for the live stream, or null if unsafe/missing.
 */
export function getSafeLiveUrl(status?: ActorStatus | null): string | null {
    if (!status?.uri) return null;
    return normalizeSafeHttpUrl(status.uri);
}

/**
 * Formats the remaining live duration (e.g. "45m left", "1h 20m left").
 */
export function getLiveDurationRemaining(expiresAt?: string | null): string | null {
    if (!expiresAt) return null;
    const expiresMs = Date.parse(expiresAt);
    if (Number.isNaN(expiresMs)) return null;

    const diffMs = expiresMs - Date.now();
    if (diffMs <= 0) return null;

    const totalMinutes = Math.ceil(diffMs / 60000);
    if (totalMinutes < 60) {
        return `${totalMinutes}m left`;
    }
    const hours = Math.floor(totalMinutes / 60);
    const minutes = totalMinutes % 60;
    return minutes > 0 ? `${hours}h ${minutes}m left` : `${hours}h left`;
}

export function getLiveDomain(rawUrl?: string | null): string | null {
    const safe = normalizeSafeHttpUrl(rawUrl);
    if (!safe) return null;
    try {
        return new URL(safe).hostname.replace(/^www\./i, '');
    } catch {
        return null;
    }
}
