using System;
using System.Collections.Generic;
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
[Route("api/drafts")]
public class DraftsController : ControllerBase
{
    private readonly IDraftService _draftService;

    public DraftsController(IDraftService draftService)
    {
        _draftService = draftService;
    }

    private bool TryGetUserId(out Guid userId)
    {
        var raw = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(raw, out userId);
    }

    [HttpGet]
    public async Task<IActionResult> GetDrafts([FromQuery] int limit = 50, [FromQuery] string? cursor = null, CancellationToken ct = default)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        try
        {
            var result = await _draftService.GetDraftsAsync(userId, limit, cursor, ct);
            return Ok(result);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost]
    public async Task<IActionResult> CreateDraft([FromBody] SaveDraftRequest request, CancellationToken ct = default)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        try
        {
            var draft = await _draftService.CreateDraftAsync(userId, request, ct);
            return Ok(draft);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> UpdateDraft(string id, [FromBody] SaveDraftRequest request, CancellationToken ct = default)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        try
        {
            var draft = await _draftService.UpdateDraftAsync(userId, id, request, ct);
            return Ok(draft);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> DeleteDraft(string id, CancellationToken ct = default)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        try
        {
            await _draftService.DeleteDraftAsync(userId, id, ct);
            return NoContent();
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }
}
