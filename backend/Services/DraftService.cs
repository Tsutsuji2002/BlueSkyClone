using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using BSkyClone.DTOs;
using BSkyClone.Models;
using BSkyClone.UnitOfWork;
using BSkyClone.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BSkyClone.Services;

public class DraftService : IDraftService
{
    private const int MaxDraftTextBytes = 10000;

    private readonly BSkyDbContext _db;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserService _userService;
    private readonly IXrpcProxyService _xrpcProxy;
    private readonly ILogger<DraftService> _logger;

    public DraftService(
        BSkyDbContext db,
        IUnitOfWork unitOfWork,
        IUserService userService,
        IXrpcProxyService xrpcProxy,
        ILogger<DraftService> logger)
    {
        _db = db;
        _unitOfWork = unitOfWork;
        _userService = userService;
        _xrpcProxy = xrpcProxy;
        _logger = logger;
    }

    private static bool IsLocalUser(User user) =>
        string.IsNullOrEmpty(user.Did) || user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase);

    private static void ValidateDraftRequest(SaveDraftRequest request)
    {
        var text = request.Text ?? string.Empty;
        if (Encoding.UTF8.GetByteCount(text) > MaxDraftTextBytes)
        {
            throw new ArgumentException("Draft text exceeds the 10,000 UTF-8 byte limit.");
        }

        if (string.IsNullOrWhiteSpace(text) &&
            string.IsNullOrWhiteSpace(request.ExternalUrl) &&
            string.IsNullOrWhiteSpace(request.QuoteUri))
        {
            throw new ArgumentException("Draft cannot be empty.");
        }
    }

    public async Task<DraftListResponseDto> GetDraftsAsync(Guid userId, int limit = 50, string? cursor = null, CancellationToken ct = default)
    {
        limit = Math.Clamp(limit <= 0 ? 50 : limit, 1, 100);
        var user = await _unitOfWork.Users.GetByIdAsync(userId)
            ?? throw new KeyNotFoundException("User not found.");

        if (IsLocalUser(user))
        {
            var rows = await _db.PostDrafts
                .AsNoTracking()
                .Where(d => d.UserId == userId)
                .OrderByDescending(d => d.UpdatedAt)
                .Take(limit)
                .ToListAsync(ct);

            var localDrafts = rows.Select(MapLocalRowToDto).ToList();
            return new DraftListResponseDto(localDrafts, null);
        }

        var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new UnauthorizedAccessException("Your Bluesky session expired. Please sign in again.");
        }

        var query = new Dictionary<string, string?> { ["limit"] = limit.ToString() };
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            query["cursor"] = cursor;
        }

        var response = await _xrpcProxy.ProxyRequestAsync(
            user.Did!,
            "app.bsky.draft.getDrafts",
            query,
            token,
            "GET",
            null,
            userId,
            ct);

        if (!response.Success)
        {
            _logger.LogWarning("app.bsky.draft.getDrafts failed for {Did}: {Status} {Content}", user.Did, response.StatusCode, response.Content);
            throw new InvalidOperationException($"Failed to load drafts from Bluesky: {response.Content}");
        }

        return ParseRemoteDraftListResponse(response.Content);
    }

    public async Task<DraftDto> CreateDraftAsync(Guid userId, SaveDraftRequest request, CancellationToken ct = default)
    {
        ValidateDraftRequest(request);
        var user = await _unitOfWork.Users.GetByIdAsync(userId)
            ?? throw new KeyNotFoundException("User not found.");

        var nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        var draftPost = BuildDraftPostDto(request);

        if (IsLocalUser(user))
        {
            var tid = ProtocolUtils.GenerateTid();
            var dto = new DraftDto(tid, nowIso, nowIso, request.DeviceId, request.DeviceName, new List<DraftPostDto> { draftPost });
            var entity = new PostDraft
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                DraftId = tid,
                PayloadJson = JsonSerializer.Serialize(dto),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            await _db.PostDrafts.AddAsync(entity, ct);
            await _db.SaveChangesAsync(ct);
            return dto;
        }

        var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new UnauthorizedAccessException("Your Bluesky session expired. Please sign in again.");
        }

        var atProtoDraft = BuildAtProtoDraftObject(request);
        var body = new { draft = atProtoDraft };

        var response = await _xrpcProxy.ProxyRequestAsync(
            user.Did!,
            "app.bsky.draft.createDraft",
            new Dictionary<string, string?>(),
            token,
            "POST",
            body,
            userId,
            ct);

        if (!response.Success)
        {
            _logger.LogWarning("app.bsky.draft.createDraft failed for {Did}: {Status} {Content}", user.Did, response.StatusCode, response.Content);
            throw new InvalidOperationException($"Failed to save draft on Bluesky: {response.Content}");
        }

        string assignedId = ProtocolUtils.GenerateTid();
        if (!string.IsNullOrWhiteSpace(response.Content))
        {
            try
            {
                using var doc = JsonDocument.Parse(response.Content);
                if (doc.RootElement.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                {
                    assignedId = idEl.GetString() ?? assignedId;
                }
            }
            catch
            {
                // Keep generated fallback only if response lacked JSON id
            }
        }

        return new DraftDto(assignedId, nowIso, nowIso, request.DeviceId, request.DeviceName, new List<DraftPostDto> { draftPost });
    }

    public async Task<DraftDto> UpdateDraftAsync(Guid userId, string draftId, SaveDraftRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(draftId))
        {
            throw new ArgumentException("Draft ID is required.");
        }
        ValidateDraftRequest(request);

        var user = await _unitOfWork.Users.GetByIdAsync(userId)
            ?? throw new KeyNotFoundException("User not found.");

        var nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        var draftPost = BuildDraftPostDto(request);

        if (IsLocalUser(user))
        {
            var existing = await _db.PostDrafts
                .FirstOrDefaultAsync(d => d.UserId == userId && d.DraftId == draftId, ct)
                ?? throw new KeyNotFoundException("Draft not found.");

            var createdIso = existing.CreatedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            var dto = new DraftDto(draftId, createdIso, nowIso, request.DeviceId, request.DeviceName, new List<DraftPostDto> { draftPost });
            existing.PayloadJson = JsonSerializer.Serialize(dto);
            existing.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return dto;
        }

        var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new UnauthorizedAccessException("Your Bluesky session expired. Please sign in again.");
        }

        var atProtoDraft = BuildAtProtoDraftObject(request);
        var body = new
        {
            draft = new
            {
                id = draftId,
                draft = atProtoDraft
            }
        };

        var response = await _xrpcProxy.ProxyRequestAsync(
            user.Did!,
            "app.bsky.draft.updateDraft",
            new Dictionary<string, string?>(),
            token,
            "POST",
            body,
            userId,
            ct);

        if (!response.Success)
        {
            _logger.LogWarning("app.bsky.draft.updateDraft failed for {Did} ({DraftId}): {Status} {Content}", user.Did, draftId, response.StatusCode, response.Content);
            throw new InvalidOperationException($"Failed to update draft on Bluesky: {response.Content}");
        }

        return new DraftDto(draftId, nowIso, nowIso, request.DeviceId, request.DeviceName, new List<DraftPostDto> { draftPost });
    }

    public async Task DeleteDraftAsync(Guid userId, string draftId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(draftId))
        {
            throw new ArgumentException("Draft ID is required.");
        }

        var user = await _unitOfWork.Users.GetByIdAsync(userId)
            ?? throw new KeyNotFoundException("User not found.");

        if (IsLocalUser(user))
        {
            var existing = await _db.PostDrafts
                .FirstOrDefaultAsync(d => d.UserId == userId && d.DraftId == draftId, ct);
            if (existing != null)
            {
                _db.PostDrafts.Remove(existing);
                await _db.SaveChangesAsync(ct);
            }
            return;
        }

        var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new UnauthorizedAccessException("Your Bluesky session expired. Please sign in again.");
        }

        var response = await _xrpcProxy.ProxyRequestAsync(
            user.Did!,
            "app.bsky.draft.deleteDraft",
            new Dictionary<string, string?>(),
            token,
            "POST",
            new { id = draftId },
            userId,
            ct);

        if (!response.Success && response.StatusCode != 404)
        {
            _logger.LogWarning("app.bsky.draft.deleteDraft failed for {Did} ({DraftId}): {Status} {Content}", user.Did, draftId, response.StatusCode, response.Content);
            throw new InvalidOperationException($"Failed to delete draft on Bluesky: {response.Content}");
        }
    }

    private static DraftPostDto BuildDraftPostDto(SaveDraftRequest req) =>
        new(
            Text: req.Text ?? string.Empty,
            Langs: req.Langs?.Where(l => !string.IsNullOrWhiteSpace(l)).Distinct().ToList(),
            Labels: req.Labels?.Where(l => !string.IsNullOrWhiteSpace(l)).Distinct().ToList(),
            ReplyRestriction: string.IsNullOrWhiteSpace(req.ReplyRestriction) ? "anyone" : req.ReplyRestriction,
            AllowQuotes: req.AllowQuotes,
            ExternalUrl: string.IsNullOrWhiteSpace(req.ExternalUrl) ? null : req.ExternalUrl.Trim(),
            ExternalTitle: string.IsNullOrWhiteSpace(req.ExternalTitle) ? null : req.ExternalTitle.Trim(),
            ExternalDescription: string.IsNullOrWhiteSpace(req.ExternalDescription) ? null : req.ExternalDescription.Trim(),
            QuoteUri: string.IsNullOrWhiteSpace(req.QuoteUri) ? null : req.QuoteUri.Trim(),
            QuoteCid: string.IsNullOrWhiteSpace(req.QuoteCid) ? null : req.QuoteCid.Trim()
        );

    private static object BuildAtProtoDraftObject(SaveDraftRequest req)
    {
        var postObj = new JsonObject
        {
            ["text"] = req.Text ?? string.Empty
        };

        var langs = req.Langs?.Where(l => !string.IsNullOrWhiteSpace(l)).Take(3).ToList();
        if (langs != null && langs.Count > 0)
        {
            var langsArr = new JsonArray();
            foreach (var lang in langs) langsArr.Add(lang);
            postObj["langs"] = langsArr;
        }

        var labels = req.Labels?.Where(l => !string.IsNullOrWhiteSpace(l)).Distinct().ToList();
        if (labels != null && labels.Count > 0)
        {
            var valuesArr = new JsonArray();
            foreach (var lbl in labels)
            {
                valuesArr.Add(new JsonObject { ["val"] = lbl });
            }
            postObj["labels"] = new JsonObject
            {
                ["$type"] = "com.atproto.label.defs#selfLabels",
                ["values"] = valuesArr
            };
        }

        if (!string.IsNullOrWhiteSpace(req.QuoteUri))
        {
            var recordObj = new JsonObject { ["uri"] = req.QuoteUri.Trim() };
            if (!string.IsNullOrWhiteSpace(req.QuoteCid))
            {
                recordObj["cid"] = req.QuoteCid.Trim();
            }
            postObj["embedRecords"] = new JsonArray
            {
                new JsonObject { ["record"] = recordObj }
            };
        }

        if (!string.IsNullOrWhiteSpace(req.ExternalUrl) &&
            Uri.TryCreate(req.ExternalUrl.Trim(), UriKind.Absolute, out var extUri) &&
            (extUri.Scheme == Uri.UriSchemeHttp || extUri.Scheme == Uri.UriSchemeHttps))
        {
            postObj["embedExternals"] = new JsonArray
            {
                new JsonObject { ["uri"] = extUri.AbsoluteUri }
            };
        }

        var draftObj = new JsonObject
        {
            ["posts"] = new JsonArray { postObj }
        };

        if (!string.IsNullOrWhiteSpace(req.DeviceId))
        {
            draftObj["deviceId"] = req.DeviceId.Trim();
        }
        if (!string.IsNullOrWhiteSpace(req.DeviceName))
        {
            draftObj["deviceName"] = req.DeviceName.Trim().Length > 100
                ? req.DeviceName.Trim().Substring(0, 100)
                : req.DeviceName.Trim();
        }

        var replyRule = req.ReplyRestriction?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(replyRule) && replyRule != "anyone" && replyRule != "everybody")
        {
            var allowArr = new JsonArray();
            if (replyRule == "mentioned")
            {
                allowArr.Add(new JsonObject { ["$type"] = "app.bsky.feed.threadgate#mentionRule" });
            }
            else if (replyRule == "following")
            {
                allowArr.Add(new JsonObject { ["$type"] = "app.bsky.feed.threadgate#followingRule" });
            }
            else if (replyRule == "followers")
            {
                allowArr.Add(new JsonObject { ["$type"] = "app.bsky.feed.threadgate#followerRule" });
            }
            // "nobody" intentionally leaves allowArr empty
            draftObj["threadgateAllow"] = allowArr;
        }

        if (!req.AllowQuotes)
        {
            draftObj["postgateEmbeddingRules"] = new JsonArray
            {
                new JsonObject { ["$type"] = "app.bsky.feed.postgate#disableRule" }
            };
        }

        return JsonSerializer.Deserialize<object>(draftObj.ToJsonString())!;
    }

    private static DraftDto MapLocalRowToDto(PostDraft row)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<DraftDto>(row.PayloadJson);
            if (parsed != null)
            {
                return parsed with
                {
                    Id = row.DraftId,
                    CreatedAt = row.CreatedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                    UpdatedAt = row.UpdatedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ")
                };
            }
        }
        catch
        {
            // Fallback below
        }

        return new DraftDto(
            row.DraftId,
            row.CreatedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            row.UpdatedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            null,
            null,
            new List<DraftPostDto>()
        );
    }

    private static DraftListResponseDto ParseRemoteDraftListResponse(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return new DraftListResponseDto(new List<DraftDto>(), null);
        }

        using var doc = JsonDocument.Parse(content);
        var root = doc.RootElement;
        var cursor = root.TryGetProperty("cursor", out var cursorEl) && cursorEl.ValueKind == JsonValueKind.String
            ? cursorEl.GetString()
            : null;

        var list = new List<DraftDto>();
        if (!root.TryGetProperty("drafts", out var draftsArr) || draftsArr.ValueKind != JsonValueKind.Array)
        {
            return new DraftListResponseDto(list, cursor);
        }

        foreach (var item in draftsArr.EnumerateArray())
        {
            var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(id)) continue;

            var createdAt = item.TryGetProperty("createdAt", out var caEl) ? caEl.GetString() ?? string.Empty : string.Empty;
            var updatedAt = item.TryGetProperty("updatedAt", out var uaEl) ? uaEl.GetString() ?? createdAt : createdAt;

            string? deviceId = null;
            string? deviceName = null;
            string replyRestriction = "anyone";
            bool allowQuotes = true;
            var posts = new List<DraftPostDto>();

            if (item.TryGetProperty("draft", out var draftObj) && draftObj.ValueKind == JsonValueKind.Object)
            {
                deviceId = draftObj.TryGetProperty("deviceId", out var di) ? di.GetString() : null;
                deviceName = draftObj.TryGetProperty("deviceName", out var dn) ? dn.GetString() : null;

                if (draftObj.TryGetProperty("threadgateAllow", out var tg) && tg.ValueKind == JsonValueKind.Array)
                {
                    if (tg.GetArrayLength() == 0)
                    {
                        replyRestriction = "nobody";
                    }
                    else
                    {
                        var types = tg.EnumerateArray()
                            .Select(r => r.TryGetProperty("$type", out var t) ? t.GetString() ?? "" : "")
                            .ToList();
                        if (types.Any(t => t.Contains("followingRule"))) replyRestriction = "following";
                        else if (types.Any(t => t.Contains("followerRule"))) replyRestriction = "followers";
                        else if (types.Any(t => t.Contains("mentionRule"))) replyRestriction = "mentioned";
                    }
                }

                if (draftObj.TryGetProperty("postgateEmbeddingRules", out var pg) && pg.ValueKind == JsonValueKind.Array)
                {
                    if (pg.EnumerateArray().Any(r =>
                        r.TryGetProperty("$type", out var t) && (t.GetString()?.Contains("disableRule") ?? false)))
                    {
                        allowQuotes = false;
                    }
                }

                if (draftObj.TryGetProperty("posts", out var postsArr) && postsArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in postsArr.EnumerateArray())
                    {
                        var text = p.TryGetProperty("text", out var tx) ? tx.GetString() ?? string.Empty : string.Empty;

                        List<string>? langs = null;
                        if (p.TryGetProperty("langs", out var lArr) && lArr.ValueKind == JsonValueKind.Array)
                        {
                            langs = lArr.EnumerateArray()
                                .Where(x => x.ValueKind == JsonValueKind.String)
                                .Select(x => x.GetString()!)
                                .ToList();
                        }

                        List<string>? labels = null;
                        if (p.TryGetProperty("labels", out var lblObj) &&
                            lblObj.ValueKind == JsonValueKind.Object &&
                            lblObj.TryGetProperty("values", out var valsArr) &&
                            valsArr.ValueKind == JsonValueKind.Array)
                        {
                            labels = valsArr.EnumerateArray()
                                .Select(v => v.TryGetProperty("val", out var ve) ? ve.GetString() : null)
                                .Where(v => !string.IsNullOrWhiteSpace(v))
                                .Select(v => v!)
                                .ToList();
                        }

                        string? externalUrl = null;
                        if (p.TryGetProperty("embedExternals", out var extArr) &&
                            extArr.ValueKind == JsonValueKind.Array &&
                            extArr.GetArrayLength() > 0)
                        {
                            var firstExt = extArr[0];
                            externalUrl = firstExt.TryGetProperty("uri", out var u) ? u.GetString() : null;
                        }

                        string? quoteUri = null;
                        string? quoteCid = null;
                        if (p.TryGetProperty("embedRecords", out var recArr) &&
                            recArr.ValueKind == JsonValueKind.Array &&
                            recArr.GetArrayLength() > 0)
                        {
                            var firstRec = recArr[0];
                            if (firstRec.TryGetProperty("record", out var rObj) && rObj.ValueKind == JsonValueKind.Object)
                            {
                                quoteUri = rObj.TryGetProperty("uri", out var qu) ? qu.GetString() : null;
                                quoteCid = rObj.TryGetProperty("cid", out var qc) ? qc.GetString() : null;
                            }
                        }

                        posts.Add(new DraftPostDto(
                            Text: text,
                            Langs: langs,
                            Labels: labels,
                            ReplyRestriction: replyRestriction,
                            AllowQuotes: allowQuotes,
                            ExternalUrl: externalUrl,
                            QuoteUri: quoteUri,
                            QuoteCid: quoteCid
                        ));
                    }
                }
            }

            list.Add(new DraftDto(id, createdAt, updatedAt, deviceId, deviceName, posts));
        }

        return new DraftListResponseDto(list, cursor);
    }
}
