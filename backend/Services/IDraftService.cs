using System;
using System.Threading;
using System.Threading.Tasks;
using BSkyClone.DTOs;

namespace BSkyClone.Services;

public interface IDraftService
{
    Task<DraftListResponseDto> GetDraftsAsync(Guid userId, int limit = 50, string? cursor = null, CancellationToken ct = default);
    Task<DraftDto> CreateDraftAsync(Guid userId, SaveDraftRequest request, CancellationToken ct = default);
    Task<DraftDto> UpdateDraftAsync(Guid userId, string draftId, SaveDraftRequest request, CancellationToken ct = default);
    Task DeleteDraftAsync(Guid userId, string draftId, CancellationToken ct = default);
}
