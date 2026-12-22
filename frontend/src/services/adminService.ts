import { API_BASE_URL } from '../constants';
import { AdminStats, AdminList, AdminConversation, AdminBlock, AdminMute, BroadcastNotificationRequest, PaginatedResult, AdminUser, AdminPost, AdminFeed, AdminInterest, AdminHashtag, AccessLog, AccessLogStats } from '../types/admin';
import { AdminAppeal, AdminReport } from '../types/moderationInbox';

export const adminService = {
    getUsers: async (skip = 0, take = 20, search?: string): Promise<PaginatedResult<AdminUser>> => {
        const query = new URLSearchParams({
            skip: skip.toString(),
            take: take.toString()
        });
        if (search) query.append('search', search);

        const response = await fetch(`${API_BASE_URL}/admin/users?${query.toString()}`, {
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to fetch users');
        return response.json();
    },

    banUser: async (id: string): Promise<void> => {
        const response = await fetch(`${API_BASE_URL}/admin/users/${id}/ban`, {
            method: 'POST',
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to ban user');
    },

    unbanUser: async (id: string): Promise<void> => {
        const response = await fetch(`${API_BASE_URL}/admin/users/${id}/unban`, {
            method: 'POST',
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to unban user');
    },

    toggleVerify: async (id: string): Promise<void> => {
        const response = await fetch(`${API_BASE_URL}/admin/users/${id}/verify`, {
            method: 'POST',
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to toggle verification');
    },

    changeUserRole: async (id: string, role: string): Promise<void> => {
        const response = await fetch(`${API_BASE_URL}/admin/users/${id}/role`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            credentials: 'include',
            body: JSON.stringify({ role })
        });
        if (!response.ok) throw new Error('Failed to change user role');
    },

    getStats: async (): Promise<AdminStats> => {
        const response = await fetch(`${API_BASE_URL}/admin/stats`, {
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to fetch stats');
        return response.json();
    },

    getLists: async (skip = 0, take = 20, search?: string): Promise<PaginatedResult<AdminList>> => {
        const query = new URLSearchParams({
            skip: skip.toString(),
            take: take.toString()
        });
        if (search) query.append('search', search);

        const response = await fetch(`${API_BASE_URL}/admin/lists?${query.toString()}`, {
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to fetch lists');
        return response.json();
    },

    deleteList: async (id: string): Promise<void> => {
        const response = await fetch(`${API_BASE_URL}/admin/lists/${id}`, {
            method: 'DELETE',
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to delete list');
    },

    getListMembers: async (listId: string, skip = 0, take = 20, search?: string): Promise<PaginatedResult<AdminUser>> => {
        const query = new URLSearchParams({
            skip: skip.toString(),
            take: take.toString()
        });
        if (search) query.append('search', search);

        const response = await fetch(`${API_BASE_URL}/admin/lists/${listId}/members?${query.toString()}`, {
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to fetch list members');
        return response.json();
    },

    getConversations: async (skip = 0, take = 20, search?: string): Promise<PaginatedResult<AdminConversation>> => {
        const query = new URLSearchParams({
            skip: skip.toString(),
            take: take.toString()
        });
        if (search) query.append('search', search);

        const response = await fetch(`${API_BASE_URL}/admin/conversations?${query.toString()}`, {
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to fetch conversations');
        return response.json();
    },

    deleteConversation: async (id: string): Promise<void> => {
        const response = await fetch(`${API_BASE_URL}/admin/conversations/${id}`, {
            method: 'DELETE',
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to delete conversation');
    },

    getBlocks: async (skip = 0, take = 20, search?: string): Promise<PaginatedResult<AdminBlock>> => {
        const query = new URLSearchParams({
            skip: skip.toString(),
            take: take.toString()
        });
        if (search) query.append('search', search);

        const response = await fetch(`${API_BASE_URL}/admin/moderation/blocks?${query.toString()}`, {
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to fetch blocks');
        return response.json();
    },

    getMutes: async (skip = 0, take = 20, search?: string): Promise<PaginatedResult<AdminMute>> => {
        const query = new URLSearchParams({
            skip: skip.toString(),
            take: take.toString()
        });
        if (search) query.append('search', search);

        const response = await fetch(`${API_BASE_URL}/admin/moderation/mutes?${query.toString()}`, {
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to fetch mutes');
        return response.json();
    },

    getPosts: async (skip = 0, take = 20, search?: string, includeDeleted = false, onlyDeleted = false): Promise<PaginatedResult<AdminPost>> => {
        const query = new URLSearchParams({
            skip: skip.toString(),
            take: take.toString(),
            includeDeleted: includeDeleted.toString(),
            onlyDeleted: onlyDeleted.toString()
        });
        if (search) query.append('search', search);

        const response = await fetch(`${API_BASE_URL}/admin/posts?${query.toString()}`, {
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to fetch posts');
        return response.json();
    },

    deletePost: async (id: string): Promise<void> => {
        const response = await fetch(`${API_BASE_URL}/admin/posts/${id}`, {
            method: 'DELETE',
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to delete post');
    },

    hidePost: async (id: string): Promise<void> => {
        const response = await fetch(`${API_BASE_URL}/admin/posts/${id}/hide`, {
            method: 'POST',
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to hide post');
    },

    deletePostPermanent: async (id: string): Promise<void> => {
        const response = await fetch(`${API_BASE_URL}/admin/posts/${id}/permanent`, {
            method: 'DELETE',
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to permanently delete post');
    },

    getFeeds: async (skip = 0, take = 20, search?: string): Promise<PaginatedResult<AdminFeed>> => {
        const query = new URLSearchParams({
            skip: skip.toString(),
            take: take.toString()
        });
        if (search) query.append('search', search);

        const response = await fetch(`${API_BASE_URL}/admin/feeds?${query.toString()}`, {
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to fetch feeds');
        return response.json();
    },

    getFeedSubscribers: async (feedId: string, skip = 0, take = 20, search?: string): Promise<PaginatedResult<AdminUser>> => {
        const query = new URLSearchParams({
            skip: skip.toString(),
            take: take.toString()
        });
        if (search) query.append('search', search);

        const response = await fetch(`${API_BASE_URL}/admin/feeds/${feedId}/subscribers?${query.toString()}`, {
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to fetch subscribers');
        return response.json();
    },

    deleteFeed: async (id: string): Promise<void> => {
        const response = await fetch(`${API_BASE_URL}/admin/feeds/${id}`, {
            method: 'DELETE',
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to delete feed');
    },

    // ... create/update feed omitted for brevity (existing) ...

    getInterests: async (skip = 0, take = 20, search?: string): Promise<PaginatedResult<AdminInterest>> => {
        const query = new URLSearchParams({
            skip: skip.toString(),
            take: take.toString()
        });
        if (search) query.append('search', search);

        const response = await fetch(`${API_BASE_URL}/admin/interests?${query.toString()}`, {
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to fetch interests');
        return response.json();
    },

    getInterestUsers: async (interest: string, skip = 0, take = 20, search?: string): Promise<PaginatedResult<AdminUser>> => {
        const query = new URLSearchParams({
            skip: skip.toString(),
            take: take.toString()
        });
        if (search) query.append('search', search);

        const response = await fetch(`${API_BASE_URL}/admin/interests/${encodeURIComponent(interest)}/users?${query.toString()}`, {
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to fetch interest users');
        return response.json();
    },

    deleteInterest: async (interest: string): Promise<void> => {
        const response = await fetch(`${API_BASE_URL}/admin/interests/${encodeURIComponent(interest)}`, {
            method: 'DELETE',
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to delete interest');
    },

    broadcastNotification: async (request: BroadcastNotificationRequest): Promise<void> => {
        const response = await fetch(`${API_BASE_URL}/admin/notifications/broadcast`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            credentials: 'include',
            body: JSON.stringify(request)
        });
        if (!response.ok) throw new Error('Failed to broadcast notification');
    },

    getHashtags: async (skip = 0, take = 20, search?: string): Promise<PaginatedResult<AdminHashtag>> => {
        const query = new URLSearchParams({
            skip: skip.toString(),
            take: take.toString()
        });
        if (search) query.append('search', search);

        const response = await fetch(`${API_BASE_URL}/admin/hashtags?${query.toString()}`, {
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to fetch hashtags');
        return response.json();
    },

    deleteHashtag: async (id: number): Promise<void> => {
        const response = await fetch(`${API_BASE_URL}/admin/hashtags/${id}`, {
            method: 'DELETE',
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to delete hashtag');
    },

    reindexSystem: async (): Promise<void> => {
        const response = await fetch(`${API_BASE_URL}/admin/system/reindex`, {
            method: 'POST',
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to reindex system');
    },

    getAccessLogs: async (skip = 0, take = 50, search?: string, action?: string, browser?: string, dateRange?: string): Promise<PaginatedResult<AccessLog>> => {
        const query = new URLSearchParams({ skip: skip.toString(), take: take.toString() });
        if (search) query.append('search', search);
        if (action && action !== 'all') query.append('action', action);
        if (browser && browser !== 'all') query.append('browser', browser);
        if (dateRange && dateRange !== 'all') query.append('dateRange', dateRange);
        const response = await fetch(`${API_BASE_URL}/admin/access-logs?${query.toString()}`, {
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to fetch access logs');
        return response.json();
    },

    getAccessLogStats: async (search?: string, browser?: string, dateRange?: string): Promise<AccessLogStats> => {
        const query = new URLSearchParams();
        if (search) query.append('search', search);
        if (browser && browser !== 'all') query.append('browser', browser);
        if (dateRange && dateRange !== 'all') query.append('dateRange', dateRange);
        const qs = query.toString();
        const response = await fetch(`${API_BASE_URL}/admin/access-logs/stats${qs ? `?${qs}` : ''}`, {
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to fetch access log stats');
        return response.json();
    },

    getModerationReports: async (skip = 0, take = 20, status = 'all', search?: string): Promise<PaginatedResult<AdminReport>> => {
        const query = new URLSearchParams({ skip: skip.toString(), take: take.toString() });
        if (status && status !== 'all') query.append('status', status);
        if (search) query.append('search', search);
        const response = await fetch(`${API_BASE_URL}/admin/moderation/reports?${query.toString()}`, {
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to fetch moderation reports');
        return response.json();
    },

    resolveModerationReport: async (
        id: string,
        payload: {
            status: string;
            resolutionNote?: string;
            issueNotice?: boolean;
            noticeActionType?: string;
            noticeTitle?: string;
            noticeMessage?: string;
            strikePoints?: number;
            expiresInDays?: number;
        }
    ): Promise<void> => {
        const response = await fetch(`${API_BASE_URL}/admin/moderation/reports/${id}`, {
            method: 'PATCH',
            headers: { 'Content-Type': 'application/json' },
            credentials: 'include',
            body: JSON.stringify(payload)
        });
        if (!response.ok) throw new Error('Failed to update report');
    },

    getModerationAppeals: async (skip = 0, take = 20, status = 'all', search?: string): Promise<PaginatedResult<AdminAppeal>> => {
        const query = new URLSearchParams({ skip: skip.toString(), take: take.toString() });
        if (status && status !== 'all') query.append('status', status);
        if (search) query.append('search', search);
        const response = await fetch(`${API_BASE_URL}/admin/moderation/appeals?${query.toString()}`, {
            credentials: 'include'
        });
        if (!response.ok) throw new Error('Failed to fetch moderation appeals');
        return response.json();
    },

    reviewModerationAppeal: async (id: string, decision: 'approved' | 'rejected', resolutionNote?: string): Promise<void> => {
        const response = await fetch(`${API_BASE_URL}/admin/moderation/appeals/${id}`, {
            method: 'PATCH',
            headers: { 'Content-Type': 'application/json' },
            credentials: 'include',
            body: JSON.stringify({ decision, resolutionNote })
        });
        if (!response.ok) throw new Error('Failed to review appeal');
    },

    issueModerationNotice: async (payload: {
        userId: string;
        actionType: string;
        title: string;
        message: string;
        subjectType?: string;
        subjectUri?: string;
        labelVal?: string;
        strikePoints?: number;
        expiresInDays?: number;
    }): Promise<void> => {
        const response = await fetch(`${API_BASE_URL}/admin/moderation/notices`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            credentials: 'include',
            body: JSON.stringify(payload)
        });
        if (!response.ok) throw new Error('Failed to issue moderation notice');
    }
};
