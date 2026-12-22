using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using BSkyClone.DTOs;
using BSkyClone.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BSkyClone.Controllers;

[Authorize]
[ApiController]
[Route("api/moderation/inbox")]
public class ModerationInboxController : ControllerBase
{
    private readonly IModerationInboxService _inboxService;
    private readonly ILogger<ModerationInboxController> _logger;

    public ModerationInboxController(
        IModerationInboxService inboxService,
        ILogger<ModerationInboxController> logger)
    {
        _inboxService = inboxService;
        _logger = logger;
    }

    private Guid? GetCurrentUserId()
    {
        var raw = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(raw, out var id) ? id : null;
    }

    [HttpGet]
    public async Task<IActionResult> GetOverview(CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (!userId.HasValue) return Unauthorized();

        try
        {
            var overview = await _inboxService.GetInboxOverviewAsync(userId.Value, ct);
            return Ok(overview);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load moderation inbox for user {UserId}", userId.Value);
            return StatusCode(500, new { message = "Failed to load moderation inbox." });
        }
    }

    [HttpGet("unread-count")]
    public async Task<IActionResult> GetUnreadCount(CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (!userId.HasValue) return Unauthorized();

        var count = await _inboxService.GetUnreadCountAsync(userId.Value, ct);
        return Ok(new { unreadCount = count });
    }

    [HttpPost("notices/{id:guid}/read")]
    public async Task<IActionResult> MarkNoticeRead(Guid id, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (!userId.HasValue) return Unauthorized();

        var updated = await _inboxService.MarkNoticeReadAsync(userId.Value, id, ct);
        if (!updated) return NotFound(new { message = "Moderation notice not found." });
        return Ok(new { success = true });
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllRead(CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (!userId.HasValue) return Unauthorized();

        await _inboxService.MarkAllReadAsync(userId.Value, ct);
        return Ok(new { success = true });
    }

    [HttpPost("notices/{id:guid}/appeal")]
    public async Task<IActionResult> SubmitAppeal(Guid id, [FromBody] CreateAppealRequest request, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (!userId.HasValue) return Unauthorized();

        try
        {
            var appeal = await _inboxService.SubmitAppealAsync(userId.Value, id, request.Reason, ct);
            return Ok(appeal);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to submit appeal for notice {NoticeId}", id);
            return StatusCode(500, new { message = "Failed to submit appeal." });
        }
    }
}

