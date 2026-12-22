import api from '../utils/api';
import { ModerationAppeal, ModerationInboxOverview } from '../types/moderationInbox';

export const moderationInboxService = {
    getOverview: async (): Promise<ModerationInboxOverview> => {
        const response = await api.get<ModerationInboxOverview>('/moderation/inbox');
        return response.data;
    },

    getUnreadCount: async (): Promise<number> => {
        const response = await api.get<{ unreadCount: number }>('/moderation/inbox/unread-count');
        return response.data?.unreadCount ?? 0;
    },

    markNoticeRead: async (noticeId: string): Promise<void> => {
        await api.post(`/moderation/inbox/notices/${noticeId}/read`);
    },

    markAllRead: async (): Promise<void> => {
        await api.post('/moderation/inbox/read-all');
    },

    submitAppeal: async (noticeId: string, reason: string): Promise<ModerationAppeal> => {
        const response = await api.post<ModerationAppeal>(`/moderation/inbox/notices/${noticeId}/appeal`, {
            reason,
        });
        return response.data;
    },
};

