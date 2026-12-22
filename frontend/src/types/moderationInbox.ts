export type StandingLevel = 'good' | 'warning' | 'at_risk' | 'suspended';

export interface AccountStanding {
    standingLevel: StandingLevel;
    activeStrikes: number;
    activeStrikePoints: number;
    totalNotices: number;
    unreadCount: number;
    nextStrikeExpiration?: string | null;
    syncedWithBluesky?: boolean;
}

export interface ModerationAppeal {
    id: string;
    noticeId: string;
    reason: string;
    status: 'pending' | 'approved' | 'rejected' | string;
    resolutionNote?: string | null;
    createdAt: string;
    reviewedAt?: string | null;
}

export interface ModerationNotice {
    id: string;
    actionType: 'warning' | 'strike' | 'label' | 'takedown' | 'suspension' | 'info' | string;
    title: string;
    message: string;
    subjectType?: string | null;
    subjectUri?: string | null;
    labelVal?: string | null;
    strikePoints: number;
    expiresAt?: string | null;
    isResolved: boolean;
    isRead: boolean;
    canAppeal: boolean;
    source: 'bluesky' | 'local' | string;
    createdAt: string;
    latestAppeal?: ModerationAppeal | null;
}

export interface SubmittedReport {
    id: string;
    subjectType: string;
    subjectUri: string;
    subjectCid?: string | null;
    reasonType: string;
    reasonText?: string | null;
    status: 'open' | 'under_review' | 'resolved' | 'action_taken' | 'dismissed' | string;
    resolutionNote?: string | null;
    source: 'bluesky' | 'local' | string;
    createdAt: string;
    reviewedAt?: string | null;
}

export interface ModerationInboxOverview {
    standing: AccountStanding;
    notices: ModerationNotice[];
    submittedReports: SubmittedReport[];
}

export interface AdminReport {
    id: string;
    subjectType: string;
    subjectUri: string;
    subjectCid?: string | null;
    reasonType: string;
    reasonText?: string | null;
    status: string;
    resolutionNote?: string | null;
    reporterId: string;
    reporterHandle: string;
    reporterDisplayName?: string | null;
    createdAt: string;
    reviewedAt?: string | null;
}

export interface AdminAppeal {
    id: string;
    noticeId: string;
    noticeTitle: string;
    noticeActionType: string;
    noticeStrikePoints: number;
    subjectUri?: string | null;
    userId: string;
    userHandle: string;
    userDisplayName?: string | null;
    reason: string;
    status: string;
    resolutionNote?: string | null;
    createdAt: string;
    reviewedAt?: string | null;
}

