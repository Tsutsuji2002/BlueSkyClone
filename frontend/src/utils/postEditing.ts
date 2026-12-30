import { Post } from '../types';

export const EDIT_WINDOW_MS = 5 * 60 * 1000;
export const BETA_FEATURES_STORAGE_KEY = 'betaFeaturesEnabled';

export function isPostEditingBetaEnabled(): boolean {
    try {
        return localStorage.getItem(BETA_FEATURES_STORAGE_KEY) === 'true';
    } catch {
        return false;
    }
}

export function getEditRemainingMs(post?: Post | null, nowMs: number = Date.now()): number {
    if (!post || !post.createdAt || post.editedAt) return 0;
    const createdMs = new Date(post.createdAt).getTime();
    if (!Number.isFinite(createdMs)) return 0;
    return Math.max(0, EDIT_WINDOW_MS - (nowMs - createdMs));
}

export function formatEditCountdown(remainingMs: number): string {
    const totalSeconds = Math.max(0, Math.ceil(remainingMs / 1000));
    const minutes = Math.floor(totalSeconds / 60);
    const seconds = totalSeconds % 60;
    return `${minutes}:${seconds.toString().padStart(2, '0')}`;
}

export function canEditPost(
    post?: Post | null,
    isOwnPost?: boolean,
    nowMs: number = Date.now(),
    requireBeta: boolean = true
): boolean {
    if (!post || !isOwnPost || post.isDeleted) return false;
    if (requireBeta && !isPostEditingBetaEnabled()) return false;
    if (post.editedAt) return false;
    return getEditRemainingMs(post, nowMs) > 0;
}
