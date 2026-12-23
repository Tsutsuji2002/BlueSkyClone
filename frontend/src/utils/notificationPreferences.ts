import { NotificationPreferenceEntry } from '../types';

export function formatNotificationInclude(include?: string): string {
    if (include === 'follows') return 'people I follow';
    if (include === 'accepted') return 'accepted chats';
    return 'everyone';
}

export function formatSocialNotificationSummary(
    entry: NotificationPreferenceEntry | undefined,
    inAppFallback: boolean | undefined,
    pushFallback: boolean | undefined,
    includeAudience = true
): string {
    const listEnabled = entry?.list ?? (inAppFallback !== false);
    const pushEnabled = entry?.push ?? (pushFallback !== false);
    const parts: string[] = [];

    if (listEnabled) parts.push('In-app');
    if (pushEnabled) parts.push(parts.length > 0 ? 'push' : 'Push');

    if (parts.length === 0) return 'Off';
    if (includeAudience) {
        parts.push(formatNotificationInclude(entry?.include));
    }
    return parts.join(', ');
}

export function formatChatNotificationSummary(entry: NotificationPreferenceEntry | undefined): string {
    const pushEnabled = entry?.push ?? true;
    if (!pushEnabled) return 'Off';
    return `Push, ${formatNotificationInclude(entry?.include)}`;
}
