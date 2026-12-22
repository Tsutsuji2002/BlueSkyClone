using System;
using System.Collections.Generic;

namespace BSkyClone.DTOs;

public record AccountStandingDto(
    string StandingLevel, // good, warning, at_risk, suspended
    int ActiveStrikes,
    int ActiveStrikePoints,
    int TotalNotices,
    int UnreadCount,
    DateTime? NextStrikeExpiration,
    bool SyncedWithBluesky = false
);

public record ModerationAppealDto(
    Guid Id,
    Guid NoticeId,
    string Reason,
    string Status, // pending, approved, rejected
    string? ResolutionNote,
    DateTime CreatedAt,
    DateTime? ReviewedAt
);

public record ModerationNoticeDto(
    Guid Id,
    string ActionType, // warning, strike, label, takedown, suspension, info
    string Title,
    string Message,
    string? SubjectType,
    string? SubjectUri,
    string? LabelVal,
    int StrikePoints,
    DateTime? ExpiresAt,
    bool IsResolved,
    bool IsRead,
    bool CanAppeal,
    string Source, // bluesky, local
    DateTime CreatedAt,
    ModerationAppealDto? LatestAppeal
);

public record SubmittedReportDto(
    Guid Id,
    string SubjectType,
    string SubjectUri,
    string? SubjectCid,
    string ReasonType,
    string? ReasonText,
    string Status, // open, under_review, resolved, action_taken, dismissed
    string? ResolutionNote,
    string Source, // bluesky, local
    DateTime CreatedAt,
    DateTime? ReviewedAt
);

public record ModerationInboxOverviewDto(
    AccountStandingDto Standing,
    List<ModerationNoticeDto> Notices,
    List<SubmittedReportDto> SubmittedReports
);

public record CreateAppealRequest(
    string Reason
);

public record CreateModerationNoticeRequest(
    Guid UserId,
    string ActionType,
    string Title,
    string Message,
    string? SubjectType = null,
    string? SubjectUri = null,
    string? LabelVal = null,
    int StrikePoints = 0,
    int? ExpiresInDays = null,
    Guid? RelatedReportId = null
);

public record ResolveReportRequest(
    string Status, // under_review, resolved, action_taken, dismissed
    string? ResolutionNote = null,
    bool IssueNotice = false,
    string? NoticeActionType = null,
    string? NoticeTitle = null,
    string? NoticeMessage = null,
    int StrikePoints = 0,
    int? ExpiresInDays = null
);

public record ReviewAppealRequest(
    string Decision, // approved, rejected
    string? ResolutionNote = null
);

public record AdminReportDto(
    Guid Id,
    string SubjectType,
    string SubjectUri,
    string? SubjectCid,
    string ReasonType,
    string? ReasonText,
    string Status,
    string? ResolutionNote,
    Guid ReporterId,
    string ReporterHandle,
    string? ReporterDisplayName,
    DateTime CreatedAt,
    DateTime? ReviewedAt
);

public record AdminAppealDto(
    Guid Id,
    Guid NoticeId,
    string NoticeTitle,
    string NoticeActionType,
    int NoticeStrikePoints,
    string? SubjectUri,
    Guid UserId,
    string UserHandle,
    string? UserDisplayName,
    string Reason,
    string Status,
    string? ResolutionNote,
    DateTime CreatedAt,
    DateTime? ReviewedAt
);

