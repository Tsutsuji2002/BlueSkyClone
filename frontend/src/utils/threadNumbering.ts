import { Post } from '../types';

export interface ThreadBadge {
    index: number;
    total: number;
}

export const MAX_THREAD_SEGMENTS = 10;

export function formatThreadNumber(index: number, total: number): string {
    return `${index}/${total}`;
}

export function getThreadNumberSuffix(index: number, total: number): string {
    return total > 1 ? ` ${index}/${total}` : '';
}

function hasExplicitThreadNumber(text: string, index: number, total: number): boolean {
    const trimmed = text.trim();
    const pattern = new RegExp(`(^|\\s)${index}\\s*\\/\\s*${total}($|\\s)`);
    if (pattern.test(trimmed)) return true;
    // Also skip if user already put a trailing "N/M" or "(N/M)" counter
    return /\(?[0-9]+\s*\/\s*[0-9]+\)?$/.test(trimmed);
}

/**
 * Safely appends " index/total" to a post's text when auto-numbering is enabled,
 * avoiding duplicate numbering if the user already wrote one manually.
 */
export function appendThreadNumber(text: string, index: number, total: number): string {
    if (total <= 1) return text;
    if (hasExplicitThreadNumber(text, index, total)) return text;
    const trimmedEnd = text.replace(/\s+$/, '');
    if (!trimmedEnd) return `${index}/${total}`;
    return `${trimmedEnd} ${index}/${total}`;
}

function getAuthorKey(post?: Post | null): string {
    if (!post?.author) return '';
    return (post.author.did || post.author.handle || post.author.id || '').toLowerCase();
}

export function getPostMapKey(post?: Post | null): string {
    if (!post) return '';
    return post.uri || post.id || '';
}

/**
 * Resolves a thread badge for a post, preferring official ATProto AppView metadata
 * (`opThreadPostIndex` / `opThreadPostCount`) and falling back to a client-computed map.
 */
export function getPostThreadBadge(
    post?: Post | null,
    fallbackMap?: Map<string, ThreadBadge>
): ThreadBadge | undefined {
    if (!post) return undefined;

    const index = post.opThreadPostIndex;
    const total = post.opThreadPostCount;
    if (
        typeof index === 'number' &&
        typeof total === 'number' &&
        total > 1 &&
        index >= 1 &&
        index <= total
    ) {
        return { index, total };
    }

    if (fallbackMap) {
        return fallbackMap.get(getPostMapKey(post));
    }

    return undefined;
}

/**
 * Given an ordered sequence of posts in a thread path, detects contiguous runs of 2+
 * posts by the same author and returns a map of postKey -> { index (1-based), total }.
 */
export function computeSelfThreadMap(posts: Post[]): Map<string, ThreadBadge> {
    const map = new Map<string, ThreadBadge>();
    if (!posts || posts.length < 2) return map;

    let runStart = 0;
    while (runStart < posts.length) {
        const authorKey = getAuthorKey(posts[runStart]);
        if (!authorKey) {
            runStart += 1;
            continue;
        }

        let runEnd = runStart;
        while (runEnd + 1 < posts.length && getAuthorKey(posts[runEnd + 1]) === authorKey) {
            runEnd += 1;
        }

        const runLength = runEnd - runStart + 1;
        if (runLength >= 2) {
            for (let offset = 0; offset < runLength; offset++) {
                const key = getPostMapKey(posts[runStart + offset]);
                if (key) {
                    map.set(key, { index: offset + 1, total: runLength });
                }
            }
        }

        runStart = runEnd + 1;
    }

    return map;
}
