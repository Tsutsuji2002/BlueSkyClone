using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BSkyClone.DTOs;
using BSkyClone.Models;
using BSkyClone.UnitOfWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BSkyClone.Services;

public class ModerationInboxService : IModerationInboxService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly BSkyDbContext _context;
    private readonly IUserService _userService;
    private readonly IXrpcProxyService _xrpcProxy;
    private readonly ILogger<ModerationInboxService> _logger;

    public ModerationInboxService(
        IUnitOfWork unitOfWork,
        BSkyDbContext context,
        IUserService userService,
        IXrpcProxyService xrpcProxy,
        ILogger<ModerationInboxService> logger)
    {
        _unitOfWork = unitOfWork;
        _context = context;
        _userService = userService;
        _xrpcProxy = xrpcProxy;
        _logger = logger;
    }

    public async Task<ModerationInboxOverviewDto> GetInboxOverviewAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user == null)
        {
            throw new Exception("User not found.");
        }

        var syncedWithBluesky = false;
        var remoteReports = new List<SubmittedReportDto>();
        AccountStandingDto? remoteStanding = null;

        if (!string.IsNullOrEmpty(user.Did) && !user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase))
        {
            var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId, false, ct);
            if (!string.IsNullOrWhiteSpace(token))
            {
                var (syncedNotices, parsedReports, parsedStanding, anySuccess) =
                    await SyncFromBlueskyModerationAsync(user, token, ct);
                syncedWithBluesky = anySuccess;
                remoteReports = parsedReports;
                remoteStanding = parsedStanding;

                if (syncedNotices.Count > 0)
                {
                    await UpsertRemoteNoticesAsync(user.Id, syncedNotices, ct);
                }
            }
        }

        var notices = await _context.ModerationNotices
            .Include(n => n.Appeals)
            .Where(n => n.UserId == userId)
            .OrderByDescending(n => n.CreatedAt)
            .ToListAsync(ct);

        var localReports = await _context.Reports
            .AsNoTracking()
            .Where(r => r.ReporterId == userId)
            .OrderByDescending(r => r.CreatedAt)
            .Take(100)
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        var activeStrikes = notices
            .Where(n => !n.IsResolved &&
                        (n.StrikePoints > 0 || string.Equals(n.ActionType, "strike", StringComparison.OrdinalIgnoreCase)) &&
                        (n.ExpiresAt == null || n.ExpiresAt > now))
            .ToList();

        var activeStrikeCount = activeStrikes.Count;
        var activeStrikePoints = activeStrikes.Sum(n => n.StrikePoints > 0 ? n.StrikePoints : 1);
        var nextExpiry = activeStrikes
            .Where(n => n.ExpiresAt.HasValue)
            .OrderBy(n => n.ExpiresAt)
            .Select(n => n.ExpiresAt)
            .FirstOrDefault();

        string standingLevel;
        if (user.IsBanned)
        {
            standingLevel = "suspended";
        }
        else if (activeStrikePoints >= 3)
        {
            standingLevel = "at_risk";
        }
        else if (activeStrikePoints > 0 || notices.Any(n => !n.IsResolved && n.ActionType is "warning" or "takedown"))
        {
            standingLevel = "warning";
        }
        else
        {
            standingLevel = remoteStanding?.StandingLevel ?? "good";
        }

        if (remoteStanding != null && standingLevel == "good" && remoteStanding.ActiveStrikes > 0)
        {
            activeStrikeCount = Math.Max(activeStrikeCount, remoteStanding.ActiveStrikes);
            activeStrikePoints = Math.Max(activeStrikePoints, remoteStanding.ActiveStrikePoints);
            standingLevel = remoteStanding.StandingLevel;
            nextExpiry ??= remoteStanding.NextStrikeExpiration;
        }

        var unreadCount = notices.Count(n => !n.IsRead);

        var noticeDtos = notices.Select(n =>
        {
            var latestAppeal = n.Appeals
                .OrderByDescending(a => a.CreatedAt)
                .FirstOrDefault();

            var appealDto = latestAppeal != null
                ? new ModerationAppealDto(
                    latestAppeal.Id,
                    latestAppeal.NoticeId,
                    latestAppeal.Reason,
                    latestAppeal.Status,
                    latestAppeal.ResolutionNote,
                    latestAppeal.CreatedAt,
                    latestAppeal.ReviewedAt)
                : null;

            var canAppeal = !n.IsResolved &&
                            !string.Equals(n.ActionType, "info", StringComparison.OrdinalIgnoreCase) &&
                            (latestAppeal == null || string.Equals(latestAppeal.Status, "rejected", StringComparison.OrdinalIgnoreCase));

            return new ModerationNoticeDto(
                n.Id,
                n.ActionType,
                n.Title,
                n.Message,
                n.SubjectType,
                n.SubjectUri,
                n.LabelVal,
                n.StrikePoints,
                n.ExpiresAt,
                n.IsResolved,
                n.IsRead,
                canAppeal,
                string.IsNullOrEmpty(n.ExternalId) ? "local" : "bluesky",
                n.CreatedAt,
                appealDto);
        }).ToList();

        var localReportDtos = localReports.Select(r => new SubmittedReportDto(
            r.Id,
            r.SubjectType,
            r.SubjectUri,
            r.SubjectCid,
            r.ReasonType,
            r.ReasonText,
            r.Status,
            r.ResolutionNote,
            "local",
            r.CreatedAt,
            r.ReviewedAt
        )).ToList();

        // Merge any remote reports that aren't already represented locally
        foreach (var remote in remoteReports)
        {
            var alreadyExists = localReportDtos.Any(l =>
                string.Equals(l.SubjectUri, remote.SubjectUri, StringComparison.OrdinalIgnoreCase) &&
                Math.Abs((l.CreatedAt - remote.CreatedAt).TotalMinutes) < 5);
            if (!alreadyExists)
            {
                localReportDtos.Add(remote);
            }
        }

        localReportDtos = localReportDtos
            .OrderByDescending(r => r.CreatedAt)
            .ToList();

        var standing = new AccountStandingDto(
            standingLevel,
            activeStrikeCount,
            activeStrikePoints,
            noticeDtos.Count,
            unreadCount,
            nextExpiry,
            syncedWithBluesky);

        return new ModerationInboxOverviewDto(standing, noticeDtos, localReportDtos);
    }

    public async Task<int> GetUnreadCountAsync(Guid userId, CancellationToken ct = default)
    {
        var localCount = await _context.ModerationNotices
            .AsNoTracking()
            .CountAsync(n => n.UserId == userId && !n.IsRead, ct);

        try
        {
            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
            if (user != null && !string.IsNullOrEmpty(user.Did) && !user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase))
            {
                var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId, false, ct);
                if (!string.IsNullOrWhiteSpace(token))
                {
                    var resp = await _xrpcProxy.ProxyRequestAsync(
                        user.Did,
                        "tools.ozone.inbox.getUnreadCount",
                        new Dictionary<string, string?>(),
                        token,
                        "GET",
                        null,
                        userId,
                        ct);

                    if (resp.Success && !string.IsNullOrWhiteSpace(resp.Content))
                    {
                        using var doc = JsonDocument.Parse(resp.Content);
                        if (doc.RootElement.TryGetProperty("count", out var countProp) && countProp.TryGetInt32(out var remoteCount))
                        {
                            return Math.Max(localCount, remoteCount);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Remote Ozone unread count lookup failed; using local count.");
        }

        return localCount;
    }

    public async Task<bool> MarkNoticeReadAsync(Guid userId, Guid noticeId, CancellationToken ct = default)
    {
        var notice = await _context.ModerationNotices
            .FirstOrDefaultAsync(n => n.Id == noticeId && n.UserId == userId, ct);
        if (notice == null) return false;

        if (!notice.IsRead)
        {
            notice.IsRead = true;
            await _context.SaveChangesAsync(ct);
        }

        return true;
    }

    public async Task MarkAllReadAsync(Guid userId, CancellationToken ct = default)
    {
        var unread = await _context.ModerationNotices
            .Where(n => n.UserId == userId && !n.IsRead)
            .ToListAsync(ct);

        if (unread.Count > 0)
        {
            foreach (var n in unread)
            {
                n.IsRead = true;
            }
            await _context.SaveChangesAsync(ct);
        }

        // Best-effort sync to Bluesky Ozone inbox seen state
        try
        {
            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
            if (user != null && !string.IsNullOrEmpty(user.Did) && !user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase))
            {
                var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId, false, ct);
                if (!string.IsNullOrWhiteSpace(token))
                {
                    await _xrpcProxy.ProxyRequestAsync(
                        user.Did,
                        "tools.ozone.inbox.updateSeen",
                        new Dictionary<string, string?>(),
                        token,
                        "POST",
                        new { seenAt = DateTime.UtcNow.ToString("o") },
                        userId,
                        ct);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Remote Ozone updateSeen failed (non-fatal).");
        }
    }

    public async Task<ModerationAppealDto> SubmitAppealAsync(Guid userId, Guid noticeId, string reason, CancellationToken ct = default)
    {
        var trimmedReason = reason?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedReason))
        {
            throw new ArgumentException("Please explain why you are appealing this moderation action.");
        }
        if (trimmedReason.Length > 1000)
        {
            throw new ArgumentException("Appeal reason must be 1000 characters or fewer.");
        }

        var notice = await _context.ModerationNotices
            .Include(n => n.Appeals)
            .FirstOrDefaultAsync(n => n.Id == noticeId && n.UserId == userId, ct);
        if (notice == null)
        {
            throw new KeyNotFoundException("Moderation notice not found.");
        }

        if (notice.IsResolved)
        {
            throw new InvalidOperationException("This moderation notice has already been resolved.");
        }

        if (notice.Appeals.Any(a => string.Equals(a.Status, "pending", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("An appeal is already pending review for this notice.");
        }

        // If this notice originated from Bluesky Ozone, best-effort forward the appeal upstream too
        if (!string.IsNullOrEmpty(notice.ExternalId))
        {
            try
            {
                var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
                if (user != null && !string.IsNullOrEmpty(user.Did))
                {
                    var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId, false, ct);
                    if (!string.IsNullOrWhiteSpace(token))
                    {
                        await _xrpcProxy.ProxyRequestAsync(
                            user.Did,
                            "tools.ozone.inbox.appealActionedSubject",
                            new Dictionary<string, string?>(),
                            token,
                            "POST",
                            new
                            {
                                id = notice.ExternalId,
                                subjectUri = notice.SubjectUri ?? user.Did,
                                reason = trimmedReason
                            },
                            userId,
                            ct);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Remote Ozone appeal submission failed for notice {NoticeId}; continuing locally.", noticeId);
            }
        }

        var appeal = new ModerationAppeal
        {
            Id = Guid.NewGuid(),
            NoticeId = notice.Id,
            UserId = userId,
            Reason = trimmedReason,
            Status = "pending",
            CreatedAt = DateTime.UtcNow
        };

        await _context.ModerationAppeals.AddAsync(appeal, ct);
        notice.IsRead = true;
        await _context.SaveChangesAsync(ct);

        return new ModerationAppealDto(
            appeal.Id,
            appeal.NoticeId,
            appeal.Reason,
            appeal.Status,
            appeal.ResolutionNote,
            appeal.CreatedAt,
            appeal.ReviewedAt);
    }

    public async Task<ModerationNoticeDto> CreateNoticeAsync(CreateModerationNoticeRequest request, Guid? adminId = null, CancellationToken ct = default)
    {
        var userExists = await _context.Users.AnyAsync(u => u.Id == request.UserId, ct);
        if (!userExists)
        {
            throw new KeyNotFoundException("Target user not found.");
        }

        var actionType = NormalizeActionType(request.ActionType);
        var title = string.IsNullOrWhiteSpace(request.Title) ? "Moderation Notice" : request.Title.Trim();
        if (title.Length > 200) title = title.Substring(0, 200);

        var notice = new ModerationNotice
        {
            Id = Guid.NewGuid(),
            UserId = request.UserId,
            ActionType = actionType,
            Title = title,
            Message = request.Message.Trim(),
            SubjectType = request.SubjectType,
            SubjectUri = request.SubjectUri,
            LabelVal = request.LabelVal,
            StrikePoints = Math.Max(0, request.StrikePoints),
            ExpiresAt = request.ExpiresInDays.HasValue && request.ExpiresInDays.Value > 0
                ? DateTime.UtcNow.AddDays(request.ExpiresInDays.Value)
                : (actionType == "strike" ? DateTime.UtcNow.AddDays(90) : null),
            IsResolved = false,
            IsRead = false,
            CreatedByAdminId = adminId,
            RelatedReportId = request.RelatedReportId,
            CreatedAt = DateTime.UtcNow
        };

        await _context.ModerationNotices.AddAsync(notice, ct);

        if (!string.IsNullOrWhiteSpace(request.LabelVal) && !string.IsNullOrWhiteSpace(request.SubjectUri))
        {
            await _context.Labels.AddAsync(new Label
            {
                Id = Guid.NewGuid(),
                Src = "at://system.moderation",
                Uri = request.SubjectUri,
                Val = request.LabelVal.Trim(),
                Neg = false,
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = notice.ExpiresAt
            }, ct);
        }

        await _context.SaveChangesAsync(ct);

        return new ModerationNoticeDto(
            notice.Id,
            notice.ActionType,
            notice.Title,
            notice.Message,
            notice.SubjectType,
            notice.SubjectUri,
            notice.LabelVal,
            notice.StrikePoints,
            notice.ExpiresAt,
            notice.IsResolved,
            notice.IsRead,
            !string.Equals(notice.ActionType, "info", StringComparison.OrdinalIgnoreCase),
            "local",
            notice.CreatedAt,
            null);
    }

    public async Task<PaginatedResult<AdminReportDto>> GetAdminReportsAsync(int skip, int take, string? status = null, string? search = null, CancellationToken ct = default)
    {
        var query = _context.Reports
            .Include(r => r.Reporter)
            .AsNoTracking()
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(status) && !string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(r => r.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(r =>
                r.SubjectUri.ToLower().Contains(term) ||
                r.ReasonType.ToLower().Contains(term) ||
                (r.ReasonText != null && r.ReasonText.ToLower().Contains(term)) ||
                r.Reporter.Handle.ToLower().Contains(term));
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(r => r.CreatedAt)
            .Skip(skip)
            .Take(take)
            .Select(r => new AdminReportDto(
                r.Id,
                r.SubjectType,
                r.SubjectUri,
                r.SubjectCid,
                r.ReasonType,
                r.ReasonText,
                r.Status,
                r.ResolutionNote,
                r.ReporterId,
                r.Reporter.Handle,
                r.Reporter.DisplayName,
                r.CreatedAt,
                r.ReviewedAt))
            .ToListAsync(ct);

        return new PaginatedResult<AdminReportDto>(items, total, skip, take);
    }

    public async Task<bool> ResolveReportAsync(Guid reportId, Guid adminId, ResolveReportRequest request, CancellationToken ct = default)
    {
        var report = await _context.Reports.FirstOrDefaultAsync(r => r.Id == reportId, ct);
        if (report == null) return false;

        var allowed = new[] { "open", "under_review", "resolved", "action_taken", "dismissed" };
        var status = request.Status?.Trim().ToLowerInvariant() ?? "resolved";
        if (!allowed.Contains(status)) status = "resolved";

        report.Status = status;
        report.ResolutionNote = string.IsNullOrWhiteSpace(request.ResolutionNote) ? null : request.ResolutionNote.Trim();
        report.ReviewedByAdminId = adminId;
        report.ReviewedAt = DateTime.UtcNow;

        if (request.IssueNotice)
        {
            var targetUser = await ResolveReportTargetUserAsync(report, ct);
            if (targetUser != null)
            {
                await CreateNoticeAsync(new CreateModerationNoticeRequest(
                    UserId: targetUser.Id,
                    ActionType: request.NoticeActionType ?? "warning",
                    Title: request.NoticeTitle ?? "Content Moderation Notice",
                    Message: request.NoticeMessage ?? request.ResolutionNote ?? "Action was taken following a moderation review.",
                    SubjectType: report.SubjectType.Contains("repoRef", StringComparison.OrdinalIgnoreCase) ? "account" : "post",
                    SubjectUri: report.SubjectUri,
                    StrikePoints: request.StrikePoints,
                    ExpiresInDays: request.ExpiresInDays,
                    RelatedReportId: report.Id), adminId, ct);
            }
        }

        await _context.SaveChangesAsync(ct);
        return true;
    }

    public async Task<PaginatedResult<AdminAppealDto>> GetAdminAppealsAsync(int skip, int take, string? status = null, string? search = null, CancellationToken ct = default)
    {
        var query = _context.ModerationAppeals
            .Include(a => a.Notice)
            .Include(a => a.User)
            .AsNoTracking()
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(status) && !string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(a => a.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(a =>
                a.Reason.ToLower().Contains(term) ||
                a.Notice.Title.ToLower().Contains(term) ||
                a.User.Handle.ToLower().Contains(term));
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(a => a.CreatedAt)
            .Skip(skip)
            .Take(take)
            .Select(a => new AdminAppealDto(
                a.Id,
                a.NoticeId,
                a.Notice.Title,
                a.Notice.ActionType,
                a.Notice.StrikePoints,
                a.Notice.SubjectUri,
                a.UserId,
                a.User.Handle,
                a.User.DisplayName,
                a.Reason,
                a.Status,
                a.ResolutionNote,
                a.CreatedAt,
                a.ReviewedAt))
            .ToListAsync(ct);

        return new PaginatedResult<AdminAppealDto>(items, total, skip, take);
    }

    public async Task<bool> ReviewAppealAsync(Guid appealId, Guid adminId, ReviewAppealRequest request, CancellationToken ct = default)
    {
        var appeal = await _context.ModerationAppeals
            .Include(a => a.Notice)
            .Include(a => a.User)
            .FirstOrDefaultAsync(a => a.Id == appealId, ct);

        if (appeal == null) return false;

        var decision = string.Equals(request.Decision, "approved", StringComparison.OrdinalIgnoreCase)
            ? "approved"
            : "rejected";

        appeal.Status = decision;
        appeal.ResolutionNote = string.IsNullOrWhiteSpace(request.ResolutionNote) ? null : request.ResolutionNote.Trim();
        appeal.ReviewedByAdminId = adminId;
        appeal.ReviewedAt = DateTime.UtcNow;

        if (decision == "approved")
        {
            appeal.Notice.IsResolved = true;

            // If this notice had a label, emit a negating label
            if (!string.IsNullOrWhiteSpace(appeal.Notice.LabelVal) && !string.IsNullOrWhiteSpace(appeal.Notice.SubjectUri))
            {
                await _context.Labels.AddAsync(new Label
                {
                    Id = Guid.NewGuid(),
                    Src = "at://system.moderation",
                    Uri = appeal.Notice.SubjectUri,
                    Val = appeal.Notice.LabelVal,
                    Neg = true,
                    CreatedAt = DateTime.UtcNow
                }, ct);
            }

            // If this was a local takedown, restore the post
            if (string.Equals(appeal.Notice.ActionType, "takedown", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(appeal.Notice.SubjectUri))
            {
                var post = await _context.Posts.FirstOrDefaultAsync(p =>
                    p.Uri == appeal.Notice.SubjectUri || p.Id.ToString() == appeal.Notice.SubjectUri, ct);
                if (post != null && post.IsDeleted == true)
                {
                    post.IsDeleted = false;
                }
            }

            // If this was a suspension appeal, unban the user
            if (string.Equals(appeal.Notice.ActionType, "suspension", StringComparison.OrdinalIgnoreCase) &&
                appeal.User.IsBanned)
            {
                appeal.User.IsBanned = false;
            }
        }

        await _context.SaveChangesAsync(ct);
        return true;
    }

    private async Task<User?> ResolveReportTargetUserAsync(Report report, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(report.SubjectUri)) return null;

        if (report.SubjectUri.StartsWith("did:", StringComparison.OrdinalIgnoreCase))
        {
            return await _context.Users.FirstOrDefaultAsync(u => u.Did == report.SubjectUri, ct);
        }

        if (Guid.TryParse(report.SubjectUri, out var uid))
        {
            return await _context.Users.FirstOrDefaultAsync(u => u.Id == uid, ct);
        }

        if (report.SubjectUri.StartsWith("at://", StringComparison.OrdinalIgnoreCase))
        {
            var parts = report.SubjectUri.Substring(5).Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0 && parts[0].StartsWith("did:", StringComparison.OrdinalIgnoreCase))
            {
                return await _context.Users.FirstOrDefaultAsync(u => u.Did == parts[0], ct);
            }
        }

        var post = await _context.Posts.Include(p => p.Author)
            .FirstOrDefaultAsync(p => p.Uri == report.SubjectUri, ct);
        return post?.Author;
    }

    private async Task<(List<ModerationNotice> Notices, List<SubmittedReportDto> Reports, AccountStandingDto? Standing, bool AnySuccess)>
        SyncFromBlueskyModerationAsync(User user, string token, CancellationToken ct)
    {
        var parsedNotices = new List<ModerationNotice>();
        var parsedReports = new List<SubmittedReportDto>();
        AccountStandingDto? parsedStanding = null;
        var anySuccess = false;

        // 1. Account Status (tools.ozone.inbox.getAccountStatus)
        try
        {
            var statusResp = await _xrpcProxy.ProxyRequestAsync(
                user.Did!,
                "tools.ozone.inbox.getAccountStatus",
                new Dictionary<string, string?>(),
                token,
                "GET",
                null,
                user.Id,
                ct);

            if (statusResp.Success && !string.IsNullOrWhiteSpace(statusResp.Content))
            {
                anySuccess = true;
                using var doc = JsonDocument.Parse(statusResp.Content);
                var root = doc.RootElement;
                var statusText = root.TryGetProperty("status", out var sProp) ? sProp.GetString()?.ToLowerInvariant() : null;
                var strikes = root.TryGetProperty("activeStrikes", out var stProp) && stProp.TryGetInt32(out var stVal) ? stVal : 0;
                var points = root.TryGetProperty("strikePoints", out var ptProp) && ptProp.TryGetInt32(out var ptVal) ? ptVal : strikes;
                DateTime? nextExpiry = root.TryGetProperty("nextStrikeExpiration", out var exProp) &&
                                       DateTime.TryParse(exProp.GetString(), out var dt)
                    ? dt.ToUniversalTime()
                    : null;

                var level = statusText switch
                {
                    "suspended" or "takedown" => "suspended",
                    "at_risk" or "atrisk" => "at_risk",
                    "warning" => "warning",
                    _ => strikes > 0 ? (points >= 3 ? "at_risk" : "warning") : "good"
                };

                parsedStanding = new AccountStandingDto(level, strikes, points, 0, 0, nextExpiry, true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "tools.ozone.inbox.getAccountStatus not available for {Did}", user.Did);
        }

        // 2. Moderation Inbox Notifications (tools.ozone.inbox.listNotifications)
        try
        {
            var notifResp = await _xrpcProxy.ProxyRequestAsync(
                user.Did!,
                "tools.ozone.inbox.listNotifications",
                new Dictionary<string, string?> { ["limit"] = "50" },
                token,
                "GET",
                null,
                user.Id,
                ct);

            if (notifResp.Success && !string.IsNullOrWhiteSpace(notifResp.Content))
            {
                anySuccess = true;
                using var doc = JsonDocument.Parse(notifResp.Content);
                if (doc.RootElement.TryGetProperty("notifications", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        var extId = item.TryGetProperty("id", out var idProp) ? idProp.ToString() : null;
                        var title = item.TryGetProperty("title", out var tProp) ? tProp.GetString() : null;
                        var message = item.TryGetProperty("message", out var mProp) ? mProp.GetString() : null;
                        var actionType = item.TryGetProperty("actionType", out var aProp) ? aProp.GetString() : "info";
                        var subjectUri = item.TryGetProperty("subjectUri", out var suProp) ? suProp.GetString() : null;
                        var labelVal = item.TryGetProperty("label", out var lProp) ? lProp.GetString() : null;
                        var isRead = item.TryGetProperty("isRead", out var rProp) && rProp.GetBoolean();
                        var points = item.TryGetProperty("strikePoints", out var spProp) && spProp.TryGetInt32(out var sp) ? sp : 0;
                        DateTime createdAt = item.TryGetProperty("createdAt", out var cProp) && DateTime.TryParse(cProp.GetString(), out var cdt)
                            ? cdt.ToUniversalTime()
                            : DateTime.UtcNow;
                        DateTime? expiresAt = item.TryGetProperty("expiresAt", out var eProp) && DateTime.TryParse(eProp.GetString(), out var edt)
                            ? edt.ToUniversalTime()
                            : null;

                        if (string.IsNullOrWhiteSpace(extId)) continue;

                        parsedNotices.Add(new ModerationNotice
                        {
                            Id = Guid.NewGuid(),
                            UserId = user.Id,
                            ExternalId = extId,
                            ActionType = NormalizeActionType(actionType),
                            Title = string.IsNullOrWhiteSpace(title) ? "Bluesky Moderation Notice" : title!,
                            Message = message ?? "Moderation action applied by Bluesky Moderation Service.",
                            SubjectType = subjectUri?.StartsWith("at://", StringComparison.OrdinalIgnoreCase) == true ? "post" : "account",
                            SubjectUri = subjectUri,
                            LabelVal = labelVal,
                            StrikePoints = points,
                            IsRead = isRead,
                            ExpiresAt = expiresAt,
                            CreatedAt = createdAt
                        });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "tools.ozone.inbox.listNotifications not available for {Did}", user.Did);
        }

        // 3. Submitted Reports (tools.ozone.inbox.listReports)
        try
        {
            var reportsResp = await _xrpcProxy.ProxyRequestAsync(
                user.Did!,
                "tools.ozone.inbox.listReports",
                new Dictionary<string, string?> { ["limit"] = "50" },
                token,
                "GET",
                null,
                user.Id,
                ct);

            if (reportsResp.Success && !string.IsNullOrWhiteSpace(reportsResp.Content))
            {
                anySuccess = true;
                using var doc = JsonDocument.Parse(reportsResp.Content);
                if (doc.RootElement.TryGetProperty("reports", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        var subjectUri = item.TryGetProperty("subjectUri", out var suProp) ? suProp.GetString() : null;
                        if (string.IsNullOrWhiteSpace(subjectUri)) continue;

                        var reasonType = item.TryGetProperty("reasonType", out var rtProp) ? rtProp.GetString() : "com.atproto.moderation.defs#reasonOther";
                        var reasonText = item.TryGetProperty("reason", out var rProp) ? rProp.GetString() : null;
                        var status = item.TryGetProperty("status", out var stProp) ? stProp.GetString() : "open";
                        var resolution = item.TryGetProperty("resolutionNote", out var rnProp) ? rnProp.GetString() : null;
                        DateTime createdAt = item.TryGetProperty("createdAt", out var cProp) && DateTime.TryParse(cProp.GetString(), out var cdt)
                            ? cdt.ToUniversalTime()
                            : DateTime.UtcNow;
                        DateTime? reviewedAt = item.TryGetProperty("reviewedAt", out var rvProp) && DateTime.TryParse(rvProp.GetString(), out var rvdt)
                            ? rvdt.ToUniversalTime()
                            : null;

                        parsedReports.Add(new SubmittedReportDto(
                            Guid.NewGuid(),
                            subjectUri.StartsWith("at://", StringComparison.OrdinalIgnoreCase) ? "com.atproto.repo.strongRef" : "com.atproto.admin.defs#repoRef",
                            subjectUri,
                            null,
                            reasonType ?? "com.atproto.moderation.defs#reasonOther",
                            reasonText,
                            status ?? "open",
                            resolution,
                            "bluesky",
                            createdAt,
                            reviewedAt));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "tools.ozone.inbox.listReports not available for {Did}", user.Did);
        }

        // 4. Official Labels applied to this user's DID via com.atproto.label.queryLabels
        try
        {
            var labelsResp = await _xrpcProxy.ProxyRequestAsync(
                "public.api.bsky.app",
                "com.atproto.label.queryLabels",
                new Dictionary<string, string?>
                {
                    ["uriPatterns"] = user.Did!,
                    ["sources"] = "did:plc:ar7c4by46qjdydhdevvrndac",
                    ["limit"] = "20"
                },
                null,
                "GET",
                null,
                user.Id,
                ct);

            if (labelsResp.Success && !string.IsNullOrWhiteSpace(labelsResp.Content))
            {
                anySuccess = true;
                using var doc = JsonDocument.Parse(labelsResp.Content);
                if (doc.RootElement.TryGetProperty("labels", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var lbl in arr.EnumerateArray())
                    {
                        var val = lbl.TryGetProperty("val", out var vProp) ? vProp.GetString() : null;
                        var neg = lbl.TryGetProperty("neg", out var nProp) && nProp.GetBoolean();
                        var uri = lbl.TryGetProperty("uri", out var uProp) ? uProp.GetString() : user.Did;
                        var cts = lbl.TryGetProperty("cts", out var cProp) && DateTime.TryParse(cProp.GetString(), out var cdt)
                            ? cdt.ToUniversalTime()
                            : DateTime.UtcNow;

                        if (string.IsNullOrWhiteSpace(val) || neg || val.StartsWith("!no-unauthenticated", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var extId = $"label:{uri}:{val}:{cts:yyyyMMddHHmmss}";
                        parsedNotices.Add(new ModerationNotice
                        {
                            Id = Guid.NewGuid(),
                            UserId = user.Id,
                            ExternalId = extId,
                            ActionType = "label",
                            Title = $"Account label applied: {val}",
                            Message = $"Bluesky Moderation Service applied the '{val}' label to your account.",
                            SubjectType = "account",
                            SubjectUri = uri,
                            LabelVal = val,
                            StrikePoints = 0,
                            IsRead = false,
                            CreatedAt = cts
                        });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "com.atproto.label.queryLabels lookup failed for {Did}", user.Did);
        }

        return (parsedNotices, parsedReports, parsedStanding, anySuccess);
    }

    private async Task UpsertRemoteNoticesAsync(Guid userId, List<ModerationNotice> remoteNotices, CancellationToken ct)
    {
        var existingExternalIds = await _context.ModerationNotices
            .Where(n => n.UserId == userId && n.ExternalId != null)
            .Select(n => n.ExternalId!)
            .ToListAsync(ct);

        var existingSet = new HashSet<string>(existingExternalIds, StringComparer.OrdinalIgnoreCase);
        var added = false;

        foreach (var notice in remoteNotices)
        {
            if (string.IsNullOrWhiteSpace(notice.ExternalId) || existingSet.Contains(notice.ExternalId))
            {
                continue;
            }

            existingSet.Add(notice.ExternalId);
            await _context.ModerationNotices.AddAsync(notice, ct);
            added = true;
        }

        if (added)
        {
            await _context.SaveChangesAsync(ct);
        }
    }

    private static string NormalizeActionType(string? actionType)
    {
        return actionType?.Trim().ToLowerInvariant() switch
        {
            "warning" => "warning",
            "strike" => "strike",
            "label" => "label",
            "takedown" => "takedown",
            "suspension" => "suspension",
            _ => "info"
        };
    }
}

