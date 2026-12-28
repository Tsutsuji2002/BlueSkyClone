export const MAX_PRONOUNS_GRAPHEMES = 20;
export const MAX_PRONOUNS_BYTES = 200;

export const PRONOUN_PRESETS = ['she/her', 'he/him', 'they/them'] as const;

const utf8Encoder = typeof TextEncoder !== 'undefined' ? new TextEncoder() : null;

/**
 * Counts Unicode grapheme clusters (matching ATProto maxGraphemes semantics).
 */
export function countGraphemes(text: string): number {
    if (!text) return 0;
    const Seg = (Intl as unknown as {
        Segmenter?: new (locales?: string, options?: { granularity: 'grapheme' }) => {
            segment: (input: string) => Iterable<unknown>;
        };
    }).Segmenter;

    if (Seg) {
        const segmenter = new Seg(undefined, { granularity: 'grapheme' });
        return Array.from(segmenter.segment(text)).length;
    }

    return Array.from(text).length;
}

/**
 * Counts UTF-8 byte length (matching ATProto maxLength byte semantics).
 */
export function countUtf8Bytes(text: string): number {
    if (!text) return 0;
    if (utf8Encoder) {
        return utf8Encoder.encode(text).length;
    }
    return unescape(encodeURIComponent(text)).length;
}

/**
 * Validates a pronouns string against ATProto limits (20 graphemes / 200 UTF-8 bytes).
 */
export function validatePronouns(raw: string): { valid: boolean; value: string; graphemes: number; bytes: number } {
    const value = raw.trim();
    const graphemes = countGraphemes(value);
    const bytes = countUtf8Bytes(value);
    return {
        valid: graphemes <= MAX_PRONOUNS_GRAPHEMES && bytes <= MAX_PRONOUNS_BYTES,
        value,
        graphemes,
        bytes,
    };
}

/**
 * Toggles a Bluesky preset pronoun pair into the current free-form value.
 * Selecting multiple presets combines their leading forms (e.g. "she/her" + "they/them" -> "she/they").
 */
export function togglePronounPreset(current: string, preset: string): string {
    const trimmed = current.trim();
    if (!trimmed) return preset;

    const lower = trimmed.toLowerCase();
    const presetLower = preset.toLowerCase();
    const [subject, object] = presetLower.split('/');

    // Parse existing slash-separated tokens
    const tokens = trimmed
        .split('/')
        .map((t) => t.trim())
        .filter(Boolean);
    const tokenLowers = tokens.map((t) => t.toLowerCase());

    // Exact match -> clear
    if (lower === presetLower) {
        return '';
    }

    // Determine which presets are currently represented
    const activeSubjects: string[] = [];
    for (const p of PRONOUN_PRESETS) {
        const [s, o] = p.split('/');
        if (tokenLowers.includes(s) || (tokenLowers.includes(o) && p === presetLower)) {
            activeSubjects.push(s);
        }
    }

    // Only apply smart combination when the current value consists purely of preset forms
    const allKnownTokens = new Set<string>(
        PRONOUN_PRESETS.flatMap((p) => p.split('/'))
    );
    const isPurePresetValue = tokenLowers.every((t) => allKnownTokens.has(t));

    if (isPurePresetValue && activeSubjects.length > 0) {
        const alreadySelected = activeSubjects.includes(subject);
        const nextSubjects = alreadySelected
            ? activeSubjects.filter((s) => s !== subject)
            : [...activeSubjects, subject];

        if (nextSubjects.length === 0) return '';
        if (nextSubjects.length === 1) {
            const match = PRONOUN_PRESETS.find((p) => p.startsWith(`${nextSubjects[0]}/`));
            return match ?? nextSubjects[0];
        }
        return nextSubjects.join('/');
    }

    // Fallback for custom free-form input: replace with preset (or clear if object/subject already matches)
    if (tokenLowers.includes(subject) && tokenLowers.includes(object)) {
        return '';
    }
    return preset;
}

/**
 * Checks whether a preset pill should appear active for the current input value.
 */
export function isPronounPresetActive(current: string, preset: string): boolean {
    const trimmed = current.trim().toLowerCase();
    if (!trimmed) return false;
    if (trimmed === preset.toLowerCase()) return true;
    const [subject] = preset.toLowerCase().split('/');
    const tokens = trimmed.split('/').map((t) => t.trim()).filter(Boolean);
    return tokens.includes(subject);
}
