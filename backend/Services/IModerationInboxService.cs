using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BSkyClone.DTOs;

namespace BSkyClone.Services;

public interface IModerationInboxService
{
    Task<ModerationInboxOverviewDto> GetInboxOverviewAsync(Guid userId, CancellationToken ct = default);
    Task<int> GetUnreadCountAsync(Guid userId, CancellationToken ct = default);
    Task<bool> MarkNoticeReadAsync(Guid userId, Guid noticeId, CancellationToken ct = default);
    Task MarkAllReadAsync(Guid userId, CancellationToken ct = default);
    Task<ModerationAppealDto> SubmitAppealAsync(Guid userId, Guid noticeId, string reason, CancellationToken ct = default);
    Task<ModerationNoticeDto> CreateNoticeAsync(CreateModerationNoticeRequest request, Guid? adminId = null, CancellationToken ct = default);

    // Admin review workflows
    Task<PaginatedResult<AdminReportDto>> GetAdminReportsAsync(int skip, int take, string? status = null, string? search = null, CancellationToken ct = default);
    Task<bool> ResolveReportAsync(Guid reportId, Guid adminId, ResolveReportRequest request, CancellationToken ct = default);
    Task<PaginatedResult<AdminAppealDto>> GetAdminAppealsAsync(int skip, int take, string? status = null, string? search = null, CancellationToken ct = default);
    Task<bool> ReviewAppealAsync(Guid appealId, Guid adminId, ReviewAppealRequest request, CancellationToken ct = default);
}

