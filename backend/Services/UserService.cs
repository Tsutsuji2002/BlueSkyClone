using BSkyClone.DTOs;
using BSkyClone.Models;
using BSkyClone.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.IO;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.AspNetCore.Http; // For QueryCollection
using BSkyClone.UnitOfWork;
using BSkyClone.Utilities;


namespace BSkyClone.Services;



public class UserService : IUserService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IConfiguration _config;
    private readonly IDistributedCache _distributedCache;
    private readonly ICacheService _cacheService;
    private readonly IXrpcProxyService _xrpcProxy;
    private readonly IRepoManager _repoManager;
    private readonly ILogger<UserService> _logger;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IServiceScopeFactory _scopeFactory;

    private string NormalizeDid(string did)
    {
        if (string.IsNullOrEmpty(did)) return did;
        did = did.Trim();
        
        // DETECT CORRUPTION: did:plc:tsutsuji2002.bsky.social -> tsutsuji2002.bsky.social
        if (did.StartsWith("did:plc:", StringComparison.OrdinalIgnoreCase) && did.Contains("."))
        {
            var handle = did.Substring(8);
            _logger.LogWarning("[NormalizeDid] Detected DID-prefixed handle corruption: {OldDid}, fixing to handle.", did);
            return handle;
        }

        return did;
    }

    // Per-user semaphores to prevent thundering-herd when token expires (e.g. ~3 AM)
    // Internal so AuthService can share the same lock to avoid parallel refresh conflicts.
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, SemaphoreSlim> _tokenRefreshLocks = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> _backgroundRefreshes = new();

    public UserService(
        IUnitOfWork unitOfWork, 
        IConfiguration config, 
        IDistributedCache distributedCache,
        ICacheService cacheService,
        IXrpcProxyService xrpcProxy,
        IRepoManager repoManager,
        ILogger<UserService> logger,
        IHttpClientFactory httpClientFactory,
        IServiceScopeFactory scopeFactory)
    {
        _unitOfWork = unitOfWork;
        _config = config;
        _distributedCache = distributedCache;
        _cacheService = cacheService;
        _xrpcProxy = xrpcProxy;
        _repoManager = repoManager;
        _logger = logger;
        _httpClientFactory = httpClientFactory;
        _scopeFactory = scopeFactory;
    }

    public async Task<User?> GetUserByIdAsync(Guid id) => await _unitOfWork.Users.GetByIdAsync(id);
    public async Task<User?> GetUserByUsernameAsync(string username) => await _unitOfWork.Users.GetByUsernameAsync(username);
    public async Task<User?> GetUserByHandleAsync(string handle) => await _unitOfWork.Users.GetByHandleAsync(handle);
    public async Task<User?> GetUserByEmailAsync(string email) => await _unitOfWork.Users.GetByEmailAsync(email);
    public async Task<IEnumerable<User>> GetUsersByIdsAsync(IEnumerable<Guid> userIds) => await _unitOfWork.Users.Query().Where(u => userIds.Contains(u.Id)).ToListAsync();
    public async Task<User?> GetUserByDidAsync(string did) => await _unitOfWork.Users.GetByDidAsync(did);

    public async Task<User> CreateUserAsync(RegisterRequest request)
    {
        CreatePasswordHash(request.Password, out byte[] passwordHash, out byte[] passwordSalt);

        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = request.Username,
            Handle = $"{request.Username.ToLower()}.{_config["DomainName"]}",
            Email = request.Email,
            DisplayName = request.DisplayName,
            PasswordHash = Convert.ToBase64String(passwordHash),
            Salt = Convert.ToBase64String(passwordSalt),
            CreatedAt = DateTime.UtcNow,
            IsVerified = false,
            Role = "user"
        };

        await _unitOfWork.Users.AddAsync(user);
        
        // Add default settings
        var settings = new UserSetting { UserId = user.Id };
        await _unitOfWork.UserSettings.AddAsync(settings);
        
        await _unitOfWork.CompleteAsync();
        return user;
    }

    public async Task<User?> AuthenticateAsync(string identifier, string password)
    {
        User? user;
        if (identifier.Contains("@"))
            user = await _unitOfWork.Users.GetByEmailAsync(identifier);
        else if (identifier.Contains("."))
            user = await _unitOfWork.Users.GetByHandleAsync(identifier);
        else
            user = await _unitOfWork.Users.GetByUsernameAsync(identifier);

        if (user == null || user.PasswordHash == "REMOTE_USER") return null;

        if (!VerifyPasswordHash(password, Convert.FromBase64String(user.PasswordHash), Convert.FromBase64String(user.Salt)))
            return null;

        return user;
    }

    public async Task<List<User>> SearchUsersAsync(string query, int limit = 10)
    {
        return await _unitOfWork.Users.Query()
            .Where(u => u.Username.Contains(query) || (u.DisplayName != null && u.DisplayName.Contains(query)) || u.Handle.Contains(query))
            .Take(limit)
            .ToListAsync();
    }

    public async Task<User> UpdateProfileAsync(Guid userId, UpdateProfileRequest request)
    {
        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        if (user == null) throw new Exception("User not found");

        var profileRecord = await GetCurrentProfileRecordNodeAsync(user)
            ?? new JsonObject
            {
                ["$type"] = "app.bsky.actor.profile"
            };

        ApplyProfileTextField(profileRecord, "displayName", request.DisplayName, value => user.DisplayName = value);
        ApplyProfileTextField(profileRecord, "description", request.Bio, value => user.Bio = value);
        if (request.Pronouns != null)
        {
            var validatedPronouns = NormalizeAndValidatePronouns(request.Pronouns);
            ApplyProfileTextField(profileRecord, "pronouns", validatedPronouns ?? string.Empty, value => user.Pronouns = value);
        }

        if (request.RemoveAvatar)
        {
            profileRecord.Remove("avatar");
            user.AvatarUrl = null;
        }
        else if (request.Avatar != null)
        {
            var avatarBlob = await UploadProfileBlobNodeAsync(user, request.Avatar);
            profileRecord["avatar"] = avatarBlob;
            var newAvatarUrl = BuildRemoteImageUrl(user.Did, avatarBlob, "avatar");
            user.AvatarUrl = newAvatarUrl;
        }

        if (request.RemoveCoverImage)
        {
            profileRecord.Remove("banner");
            user.CoverImageUrl = null;
        }
        else if (request.CoverImage != null)
        {
            var bannerBlob = await UploadProfileBlobNodeAsync(user, request.CoverImage);
            profileRecord["banner"] = bannerBlob;
            user.CoverImageUrl = BuildRemoteImageUrl(user.Did, bannerBlob, "banner");
        }

        List<string> staleLinkRecordUris = new();
        if (request.ProfileLinksJson != null)
        {
            var normalizedLinks = ValidateAndNormalizeProfileLinks(request.ProfileLinksJson);
            staleLinkRecordUris = await SyncUserProfileLinksAsync(user, normalizedLinks, profileRecord);
        }

        await SaveProfileRecordAsync(user, profileRecord);

        if (staleLinkRecordUris.Count > 0)
        {
            await CleanupOldAtProtoLinkRecordsAsync(user, staleLinkRecordUris);
        }
        
        // CRITICAL: Mark entity as modified to ensure EF tracks the change
        _unitOfWork.Users.Update(user);
        
        await _unitOfWork.CompleteAsync();

        // Invalidate cached profile views for this user so updated links/bio appear immediately
        await InvalidateRemoteProfileCacheAsync(user);
        
        return user;
    }

    private async Task InvalidateRemoteProfileCacheAsync(User user)
    {
        if (!string.IsNullOrWhiteSpace(user.Handle))
        {
            await _cacheService.RemoveAsync($"remote_profile_v6:{user.Handle}:{user.Id}");
            await _cacheService.RemoveAsync($"remote_profile_v6:{user.Handle}:{Guid.Empty}");
        }
        if (!string.IsNullOrWhiteSpace(user.Did))
        {
            await _cacheService.RemoveAsync($"remote_profile_v6:{user.Did}:{user.Id}");
            await _cacheService.RemoveAsync($"remote_profile_v6:{user.Did}:{Guid.Empty}");
        }
    }

    public async Task<User> SetLiveStatusAsync(Guid userId, SetLiveStatusRequest request)
    {
        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        if (user == null) throw new Exception("User not found");

        var rawUrl = request.Url?.Trim() ?? string.Empty;
        if (rawUrl.Length > 2048 ||
            !Uri.TryCreate(rawUrl, UriKind.Absolute, out var parsedUri) ||
            (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new Exception("Please enter a valid http:// or https:// stream URL.");
        }

        var durationMinutes = Math.Clamp(request.DurationMinutes <= 0 ? 60 : request.DurationMinutes, 1, 240);
        var now = DateTimeOffset.UtcNow;
        var createdAt = now.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        var expiresAt = now.AddMinutes(durationMinutes).ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        var title = string.IsNullOrWhiteSpace(request.Title) ? parsedUri.Host : request.Title.Trim();
        if (title.Length > 120) title = title.Substring(0, 120);
        var description = string.IsNullOrWhiteSpace(request.Description) ? string.Empty : request.Description.Trim();
        if (description.Length > 300) description = description.Substring(0, 300);

        var statusRecord = new JsonObject
        {
            ["$type"] = "app.bsky.actor.status",
            ["status"] = "app.bsky.actor.status#live",
            ["durationMinutes"] = durationMinutes,
            ["createdAt"] = createdAt,
            ["embed"] = new JsonObject
            {
                ["$type"] = "app.bsky.embed.external",
                ["external"] = new JsonObject
                {
                    ["uri"] = parsedUri.AbsoluteUri,
                    ["title"] = title,
                    ["description"] = description
                }
            }
        };

        var isLocalUser = string.IsNullOrEmpty(user.Did) || user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase);
        if (isLocalUser)
        {
            var localRecord = JsonSerializer.Deserialize<object>(statusRecord.ToJsonString())
                ?? throw new Exception("Failed to serialize local status record.");
            await _repoManager.CreateRecordAsync(user.Did!, "app.bsky.actor.status", localRecord, "self");
        }
        else
        {
            var token = await GetOrRefreshBlueskyTokenAsync(user.Id);
            if (string.IsNullOrWhiteSpace(token))
            {
                throw new Exception("Your Bluesky session expired. Please sign in again.");
            }

            var body = new
            {
                repo = user.Did,
                collection = "app.bsky.actor.status",
                rkey = "self",
                record = JsonSerializer.Deserialize<object>(statusRecord.ToJsonString())
            };

            var response = await _xrpcProxy.ProxyRequestAsync(
                user.Did!,
                "com.atproto.repo.putRecord",
                new Dictionary<string, string?>(),
                token,
                "POST",
                body,
                user.Id);

            if (!response.Success)
            {
                throw new Exception($"Bluesky live status update failed: {response.Content}");
            }
        }

        var dto = new ActorStatusDto(
            Status: "app.bsky.actor.status#live",
            IsActive: true,
            ExpiresAt: expiresAt,
            Uri: parsedUri.AbsoluteUri,
            Title: title,
            Description: string.IsNullOrEmpty(description) ? null : description,
            Thumb: null,
            DurationMinutes: durationMinutes,
            CreatedAt: createdAt
        );

        user.StatusJson = SerializeActorStatus(dto);
        _unitOfWork.Users.Update(user);
        await _unitOfWork.CompleteAsync();
        await InvalidateRemoteProfileCacheAsync(user);

        return user;
    }

    public async Task<User> ClearLiveStatusAsync(Guid userId)
    {
        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        if (user == null) throw new Exception("User not found");

        var isLocalUser = string.IsNullOrEmpty(user.Did) || user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase);
        if (isLocalUser)
        {
            try
            {
                await _repoManager.DeleteRecordAsync(user.Did!, "app.bsky.actor.status", "self");
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Non-fatal failure clearing local live status for {Did}", user.Did);
            }
        }
        else
        {
            var token = await GetOrRefreshBlueskyTokenAsync(user.Id);
            if (string.IsNullOrWhiteSpace(token))
            {
                throw new Exception("Your Bluesky session expired. Please sign in again.");
            }

            var body = new
            {
                repo = user.Did,
                collection = "app.bsky.actor.status",
                rkey = "self"
            };

            var response = await _xrpcProxy.ProxyRequestAsync(
                user.Did!,
                "com.atproto.repo.deleteRecord",
                new Dictionary<string, string?>(),
                token,
                "POST",
                body,
                user.Id);

            if (!response.Success &&
                response.StatusCode != 404 &&
                !(response.Content?.Contains("Could not locate record", StringComparison.OrdinalIgnoreCase) == true) &&
                !(response.Content?.Contains("RecordNotFound", StringComparison.OrdinalIgnoreCase) == true))
            {
                _logger.LogWarning("Failed to delete remote app.bsky.actor.status for {Did}: {Content}", user.Did, response.Content);
                throw new Exception($"Failed to end live status on Bluesky: {response.Content}");
            }
        }

        user.StatusJson = null;
        _unitOfWork.Users.Update(user);
        await _unitOfWork.CompleteAsync();
        await InvalidateRemoteProfileCacheAsync(user);

        return user;
    }

    public static string? SerializeActorStatus(ActorStatusDto? status)
    {
        if (status == null || !status.IsActive) return null;
        return JsonSerializer.Serialize(status);
    }

    public static ActorStatusDto? DeserializeActorStatus(string? statusJson)
    {
        if (string.IsNullOrWhiteSpace(statusJson)) return null;
        try
        {
            var dto = JsonSerializer.Deserialize<ActorStatusDto>(statusJson);
            if (dto == null || !dto.IsActive) return null;
            if (!string.Equals(dto.Status, "app.bsky.actor.status#live", StringComparison.OrdinalIgnoreCase)) return null;
            if (!string.IsNullOrWhiteSpace(dto.ExpiresAt) &&
                DateTimeOffset.TryParse(dto.ExpiresAt, out var expiresAt) &&
                expiresAt <= DateTimeOffset.UtcNow)
            {
                return null;
            }
            return dto;
        }
        catch
        {
            return null;
        }
    }

    public static ActorStatusDto? ParseActorStatusFromElement(JsonElement root)
    {
        if (!root.TryGetProperty("status", out var statusEl) || statusEl.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var statusVal = statusEl.TryGetProperty("status", out var sv) ? sv.GetString() : null;
        if (!string.Equals(statusVal, "app.bsky.actor.status#live", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(statusVal, "live", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        statusVal = "app.bsky.actor.status#live";

        var isActive = !statusEl.TryGetProperty("isActive", out var activeEl) ||
                       (activeEl.ValueKind == JsonValueKind.True);
        if (!isActive) return null;

        var expiresAt = statusEl.TryGetProperty("expiresAt", out var expEl) ? expEl.GetString() : null;
        if (!string.IsNullOrWhiteSpace(expiresAt) &&
            DateTimeOffset.TryParse(expiresAt, out var expDto) &&
            expDto <= DateTimeOffset.UtcNow)
        {
            return null;
        }

        string? uri = null;
        string? title = null;
        string? description = null;
        string? thumb = null;
        int? durationMinutes = null;
        string? createdAt = null;

        if (statusEl.TryGetProperty("embed", out var embedEl) && embedEl.ValueKind == JsonValueKind.Object)
        {
            if (embedEl.TryGetProperty("external", out var extEl) && extEl.ValueKind == JsonValueKind.Object)
            {
                uri = extEl.TryGetProperty("uri", out var u) ? u.GetString() : null;
                title = extEl.TryGetProperty("title", out var ti) ? ti.GetString() : null;
                description = extEl.TryGetProperty("description", out var de) ? de.GetString() : null;
                thumb = extEl.TryGetProperty("thumb", out var th) ? th.GetString() : null;
            }
        }

        if (statusEl.TryGetProperty("record", out var recEl) && recEl.ValueKind == JsonValueKind.Object)
        {
            if (recEl.TryGetProperty("durationMinutes", out var dm) && dm.TryGetInt32(out var dmVal))
            {
                durationMinutes = dmVal;
            }
            createdAt = recEl.TryGetProperty("createdAt", out var ca) ? ca.GetString() : null;
        }

        return new ActorStatusDto(
            Status: statusVal!,
            IsActive: true,
            ExpiresAt: expiresAt,
            Uri: uri,
            Title: title,
            Description: description,
            Thumb: thumb,
            DurationMinutes: durationMinutes,
            CreatedAt: createdAt
        );
    }

    private sealed record NormalizedProfileLinkInput(string Url, string? Title, string? IconUrl);

    private static List<NormalizedProfileLinkInput> ValidateAndNormalizeProfileLinks(string profileLinksJson)
    {
        if (string.IsNullOrWhiteSpace(profileLinksJson))
        {
            return new List<NormalizedProfileLinkInput>();
        }

        List<ProfileLinkDto>? rawLinks;
        try
        {
            rawLinks = JsonSerializer.Deserialize<List<ProfileLinkDto>>(
                profileLinksJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            throw new Exception("Profile links payload is invalid JSON.");
        }

        if (rawLinks == null || rawLinks.Count == 0)
        {
            return new List<NormalizedProfileLinkInput>();
        }

        if (rawLinks.Count > 10)
        {
            throw new Exception("You can add up to 10 profile links.");
        }

        var normalized = new List<NormalizedProfileLinkInput>(rawLinks.Count);
        foreach (var item in rawLinks)
        {
            var url = item.Url?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(url))
            {
                throw new Exception("Each profile link must include a URL.");
            }

            if (url.Length > 2048 ||
                !Uri.TryCreate(url, UriKind.Absolute, out var parsedUri) ||
                (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps))
            {
                throw new Exception($"Invalid profile link URL: {url}");
            }

            var title = string.IsNullOrWhiteSpace(item.Title) ? null : item.Title.Trim();
            if (title != null && title.Length > 64)
            {
                throw new Exception("Profile link titles must be 64 characters or fewer.");
            }

            var iconUrl = string.IsNullOrWhiteSpace(item.IconUrl) ? null : item.IconUrl.Trim();
            if (iconUrl != null &&
                (iconUrl.Length > 2048 ||
                 !Uri.TryCreate(iconUrl, UriKind.Absolute, out var parsedIcon) ||
                 (parsedIcon.Scheme != Uri.UriSchemeHttp && parsedIcon.Scheme != Uri.UriSchemeHttps)))
            {
                iconUrl = null;
            }

            normalized.Add(new NormalizedProfileLinkInput(parsedUri.AbsoluteUri, title, iconUrl));
        }

        return normalized;
    }

    private async Task<List<string>> SyncUserProfileLinksAsync(
        User user,
        List<NormalizedProfileLinkInput> normalizedLinks,
        JsonObject profileRecord)
    {
        var existingLinks = await _unitOfWork.ProfileLinks.Query()
            .Where(l => l.UserId == user.Id)
            .ToListAsync();

        var oldRecordUris = existingLinks
            .Where(l => !string.IsNullOrWhiteSpace(l.RecordUri))
            .Select(l => l.RecordUri!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var oldLink in existingLinks)
        {
            _unitOfWork.ProfileLinks.Remove(oldLink);
        }

        user.ProfileLinks.Clear();

        if (normalizedLinks.Count == 0)
        {
            profileRecord.Remove("links");
            return oldRecordUris;
        }

        var isLocalUser = string.IsNullOrEmpty(user.Did) || user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase);
        string? remoteToken = null;
        if (!isLocalUser)
        {
            remoteToken = await GetOrRefreshBlueskyTokenAsync(user.Id);
            if (string.IsNullOrWhiteSpace(remoteToken))
            {
                throw new Exception("Your Bluesky session expired. Please sign in again before editing your profile.");
            }
        }

        var strongRefs = new JsonArray();

        for (int i = 0; i < normalizedLinks.Count; i++)
        {
            var input = normalizedLinks[i];
            string? recordUri = null;
            string? recordCid = null;

            if (!string.IsNullOrEmpty(user.Did))
            {
                (recordUri, recordCid, var syncOk, var errorMessage) = await TryCreateAtProtoLinkRecordAsync(user, input, isLocalUser, remoteToken);
                if (!syncOk)
                {
                    throw new Exception(errorMessage ?? "Failed to sync profile link to Bluesky.");
                }

                if (!string.IsNullOrEmpty(recordUri) && !string.IsNullOrEmpty(recordCid))
                {
                    strongRefs.Add(new JsonObject
                    {
                        ["uri"] = recordUri,
                        ["cid"] = recordCid
                    });
                }
            }

            var entity = new ProfileLink
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                Url = input.Url,
                Title = input.Title,
                IconUrl = input.IconUrl,
                SortOrder = i,
                RecordUri = recordUri,
                RecordCid = recordCid,
                CreatedAt = DateTime.UtcNow
            };

            await _unitOfWork.ProfileLinks.AddAsync(entity);
            user.ProfileLinks.Add(entity);
        }

        if (strongRefs.Count == normalizedLinks.Count)
        {
            profileRecord["links"] = strongRefs;
        }

        return oldRecordUris;
    }

    private async Task<(string? Uri, string? Cid, bool Success, string? ErrorMessage)> TryCreateAtProtoLinkRecordAsync(
        User user,
        NormalizedProfileLinkInput link,
        bool isLocalUser,
        string? remoteToken)
    {
        try
        {
            var recordPayload = new Dictionary<string, object>
            {
                ["$type"] = "app.bsky.actor.link",
                ["url"] = link.Url,
                ["createdAt"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ")
            };
            if (!string.IsNullOrEmpty(link.Title))
            {
                recordPayload["title"] = link.Title;
            }

            if (isLocalUser)
            {
                var rkey = ProtocolUtils.GenerateTid();
                var localCid = await _repoManager.CreateRecordAsync(user.Did!, "app.bsky.actor.link", recordPayload, rkey);
                return ($"at://{user.Did}/app.bsky.actor.link/{rkey}", localCid, true, null);
            }

            if (string.IsNullOrWhiteSpace(remoteToken))
            {
                return (null, null, false, "Your Bluesky session expired. Please sign in again before editing your profile.");
            }

            var body = new
            {
                repo = user.Did,
                collection = "app.bsky.actor.link",
                record = recordPayload
            };

            var response = await _xrpcProxy.ProxyRequestAsync(
                user.Did!,
                "com.atproto.repo.createRecord",
                new Dictionary<string, string?>(),
                remoteToken,
                "POST",
                body,
                user.Id);

            if (!response.Success || string.IsNullOrWhiteSpace(response.Content))
            {
                _logger.LogWarning("Failed to create remote app.bsky.actor.link record for {Did}: {Content}", user.Did, response.Content);
                return (null, null, false, $"Bluesky profile link sync failed: {response.Content}");
            }

            using var doc = JsonDocument.Parse(response.Content);
            var uri = doc.RootElement.TryGetProperty("uri", out var uriProp) ? uriProp.GetString() : null;
            var cid = doc.RootElement.TryGetProperty("cid", out var cidProp) ? cidProp.GetString() : null;
            var valid = !string.IsNullOrEmpty(uri) && !string.IsNullOrEmpty(cid);
            return (uri, cid, valid, valid ? null : "Bluesky returned an invalid link record response.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Unable to sync app.bsky.actor.link record for {Did}", user.Did);
            return (null, null, false, $"Unable to sync profile link to Bluesky: {ex.Message}");
        }
    }

    private async Task CleanupOldAtProtoLinkRecordsAsync(User user, List<string> oldRecordUris)
    {
        if (string.IsNullOrEmpty(user.Did) || oldRecordUris.Count == 0) return;

        var isLocalUser = user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase);
        string? remoteToken = isLocalUser ? null : await GetOrRefreshBlueskyTokenAsync(user.Id);

        foreach (var uri in oldRecordUris)
        {
            try
            {
                // Format: at://<did>/<collection>/<rkey>
                if (!uri.StartsWith("at://", StringComparison.OrdinalIgnoreCase)) continue;
                var parts = uri.Substring(5).Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 3) continue;
                var collection = parts[1];
                var rkey = parts[2];

                if (isLocalUser)
                {
                    await _repoManager.DeleteRecordAsync(user.Did, collection, rkey);
                }
                else if (!string.IsNullOrWhiteSpace(remoteToken))
                {
                    var body = new
                    {
                        repo = user.Did,
                        collection,
                        rkey
                    };
                    await _xrpcProxy.ProxyRequestAsync(
                        user.Did,
                        "com.atproto.repo.deleteRecord",
                        new Dictionary<string, string?>(),
                        remoteToken,
                        "POST",
                        body,
                        user.Id);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Non-fatal cleanup failure for old profile link record {Uri}", uri);
            }
        }
    }

    private static string? NormalizeAndValidatePronouns(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        var graphemes = new StringInfo(trimmed).LengthInTextElements;
        if (graphemes > 20)
        {
            throw new Exception("Pronouns must be 20 characters or fewer.");
        }

        var byteCount = Encoding.UTF8.GetByteCount(trimmed);
        if (byteCount > 200)
        {
            throw new Exception("Pronouns must be 200 UTF-8 bytes or fewer.");
        }

        return trimmed;
    }

    private static void ApplyProfileTextField(JsonObject profileRecord, string fieldName, string? incomingValue, Action<string?> updateLocal)
    {
        if (incomingValue == null)
        {
            return;
        }

        var normalized = string.IsNullOrWhiteSpace(incomingValue) ? null : incomingValue.Trim();
        updateLocal(normalized);

        if (normalized == null)
        {
            profileRecord.Remove(fieldName);
        }
        else
        {
            profileRecord[fieldName] = normalized;
        }
    }

    private async Task<JsonObject?> GetCurrentProfileRecordNodeAsync(User user)
    {
        try
        {
            var response = await _xrpcProxy.ProxyRequestAsync(
                user.Did!,
                "com.atproto.repo.getRecord",
                new Dictionary<string, string?>
                {
                    ["repo"] = user.Did,
                    ["collection"] = "app.bsky.actor.profile",
                    ["rkey"] = "self"
                });

            if (!response.Success || string.IsNullOrWhiteSpace(response.Content))
            {
                return null;
            }

            var root = JsonNode.Parse(response.Content)?.AsObject();
            return root?["value"]?.AsObject();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read current ATProto profile record for {Did}", user.Did);
            return null;
        }
    }

    private async Task<JsonNode> UploadProfileBlobNodeAsync(User user, IFormFile file)
    {
        if (file.Length <= 0)
        {
            throw new Exception("Selected image is empty.");
        }

        var mimeType = NormalizeProfileImageMimeType(file.ContentType, file.FileName);

        if (user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase))
        {
            await using var localStream = file.OpenReadStream();
            var cid = await _repoManager.UploadBlobAsync(user.Did, localStream, mimeType);
            return CreateBlobNode(cid, mimeType, file.Length);
        }

        var token = await GetOrRefreshBlueskyTokenAsync(user.Id);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new Exception("Your Bluesky session expired. Please sign in again before editing your profile.");
        }

        await using var stream = file.OpenReadStream();
        var result = await _xrpcProxy.ProxyRequestAsync(
            user.Did!,
            "com.atproto.repo.uploadBlob",
            new Dictionary<string, string?>(),
            token,
            "POST",
            stream,
            user.Id,
            mimeType);

        if (!result.Success)
        {
            throw new Exception($"Bluesky blob upload failed: {result.Content}");
        }

        var responseNode = JsonNode.Parse(result.Content)?.AsObject();
        var blobNode = responseNode?["blob"]?.DeepClone();
        if (blobNode == null)
        {
            throw new Exception("Bluesky blob upload returned an invalid response.");
        }

        return blobNode;
    }

    private async Task SaveProfileRecordAsync(User user, JsonObject profileRecord)
    {
        if (user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase))
        {
            var localRecord = JsonSerializer.Deserialize<object>(profileRecord.ToJsonString())
                ?? throw new Exception("Failed to serialize local profile record.");
            await _repoManager.CreateRecordAsync(user.Did, "app.bsky.actor.profile", localRecord, "self");
            return;
        }

        var token = await GetOrRefreshBlueskyTokenAsync(user.Id);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new Exception("Your Bluesky session expired. Please sign in again before editing your profile.");
        }

        var body = new
        {
            repo = user.Did,
            collection = "app.bsky.actor.profile",
            rkey = "self",
            record = JsonSerializer.Deserialize<object>(profileRecord.ToJsonString())
        };

        var response = await _xrpcProxy.ProxyRequestAsync(
            user.Did!,
            "com.atproto.repo.putRecord",
            new Dictionary<string, string?>(),
            token,
            "POST",
            body,
            user.Id);

        if (!response.Success)
        {
            throw new Exception($"Bluesky profile update failed: {response.Content}");
        }
    }

    private static string NormalizeProfileImageMimeType(string? contentType, string fileName)
    {
        if (!string.IsNullOrWhiteSpace(contentType) && contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return contentType;
        }

        var extension = Path.GetExtension(fileName)?.ToLowerInvariant();
        return extension switch
        {
            ".png" => "image/png",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            _ => "image/jpeg"
        };
    }

    private static JsonObject CreateBlobNode(string cid, string mimeType, long size)
    {
        return new JsonObject
        {
            ["$type"] = "blob",
            ["ref"] = new JsonObject
            {
                ["$link"] = cid
            },
            ["mimeType"] = mimeType,
            ["size"] = size
        };
    }

    private static string? BuildRemoteImageUrl(string? did, JsonNode blobNode, string imageType)
    {
        var cid = blobNode["ref"]?["$link"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(did) || string.IsNullOrWhiteSpace(cid) || did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return $"https://cdn.bsky.app/img/{imageType}/plain/{did}/{cid}@jpeg";
    }

    public async Task<User> UpdateAccountAsync(Guid userId, UpdateAccountRequest request)
    {
        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        if (user == null) throw new Exception("User not found");

        if (request.Email != null) user.Email = request.Email;
        if (request.Username != null) {
            user.Username = request.Username;
            user.Handle = $"{request.Username.ToLower()}.{_config["DomainName"]}";
        }

        _unitOfWork.Users.Update(user);
        await _unitOfWork.CompleteAsync();
        return user;
    }

    public async Task<UserSetting> UpdateSettingsAsync(Guid userId, UserSettingDto request)
    {
        var settings = await _unitOfWork.UserSettings.Query().FirstOrDefaultAsync(s => s.UserId == userId);
        bool isNew = settings == null;
        
        if (isNew)
        {
            settings = new UserSetting { UserId = userId };
            await _unitOfWork.UserSettings.AddAsync(settings);
        }

        // Map DTO to Model using reflection to support partial updates
        var dtoProps = typeof(UserSettingDto).GetProperties();
        var modelType = typeof(UserSetting);
        bool hasNotificationChange = request.NotificationPreferences.HasValue;

        foreach (var prop in dtoProps)
        {
            if (prop.Name == nameof(UserSettingDto.NotificationPreferences))
            {
                continue;
            }
            var val = prop.GetValue(request);
            if (val != null)
            {
                if (prop.Name.Contains("Notify", StringComparison.Ordinal))
                {
                    hasNotificationChange = true;
                }
                var modelProp = modelType.GetProperty(prop.Name);
                if (modelProp != null && modelProp.CanWrite)
                {
                    // If DTO is JsonElement but model is string, serialize it
                    if (val is System.Text.Json.JsonElement jsonElem && modelProp.PropertyType == typeof(string))
                    {
                        modelProp.SetValue(settings, System.Text.Json.JsonSerializer.Serialize(jsonElem));
                    }
                    else
                    {
                        modelProp.SetValue(settings, val);
                    }
                }
            }
        }

        JsonObject? mergedNotifPrefs = null;
        if (hasNotificationChange || string.IsNullOrWhiteSpace(settings.NotificationPreferencesJson))
        {
            JsonObject? incomingPatch = null;
            if (request.NotificationPreferences.HasValue && request.NotificationPreferences.Value.ValueKind == JsonValueKind.Object)
            {
                incomingPatch = JsonNode.Parse(request.NotificationPreferences.Value.GetRawText()) as JsonObject;
            }
            mergedNotifPrefs = MergeNotificationPreferences(settings, request, incomingPatch);
            settings.NotificationPreferencesJson = mergedNotifPrefs.ToJsonString();
        }

        // Only call Update if it's an existing entity (not newly added)
        if (!isNew)
        {
            _unitOfWork.UserSettings.Update(settings);
        }
        
        await _unitOfWork.CompleteAsync();

        if (request.EnableAdultContent.HasValue ||
            request.AdultContentFilter != null ||
            request.SexuallyExplicitFilter != null ||
            request.GraphicMediaFilter != null ||
            request.NonSexualNudityFilter != null ||
            request.DefaultReplyRestriction != null ||
            request.DefaultAllowQuotes.HasValue)
        {
            await PushSettingsToAtProtoAsync(userId, settings, request);
        }

        if (hasNotificationChange && mergedNotifPrefs != null)
        {
            await PushNotificationPreferencesToAtProtoAsync(userId, settings, request, mergedNotifPrefs);
        }

        return settings;
    }

    public async Task<UserSetting> GetSettingsAsync(Guid userId)
    {
        var settings = await _unitOfWork.UserSettings.Query().FirstOrDefaultAsync(s => s.UserId == userId);
        if (settings == null)
        {
            settings = new UserSetting { UserId = userId };
            await _unitOfWork.UserSettings.AddAsync(settings);
            await _unitOfWork.CompleteAsync();
        }
        return settings;
    }

    private const string OfficialBskyModerationDid = "did:plc:ar7c4by46qjdydhdevvrndac";

    private static readonly (string Label, string PropertyName)[] AdultContentLabelMap =
    {
        ("porn", nameof(UserSetting.AdultContentFilter)),
        ("sexual", nameof(UserSetting.SexuallyExplicitFilter)),
        ("graphic-media", nameof(UserSetting.GraphicMediaFilter)),
        ("nudity", nameof(UserSetting.NonSexualNudityFilter))
    };

    private static string NormalizeAtProtoVisibilityToLocal(string? visibility) =>
        visibility?.ToLowerInvariant() switch
        {
            "hide" => "hide",
            "warn" => "warn",
            "show" or "ignore" => "show",
            _ => "warn"
        };

    private static string NormalizeLocalVisibilityToAtProto(string? filter) =>
        filter?.ToLowerInvariant() switch
        {
            "hide" => "hide",
            "warn" => "warn",
            "show" or "ignore" => "ignore",
            _ => "warn"
        };

    private async Task<(bool Success, string? Token, JsonArray? Preferences)> FetchPreferencesArrayWithRetryAsync(
        string did, Guid userId, string? initialToken = null, CancellationToken ct = default)
    {
        var token = !string.IsNullOrEmpty(initialToken)
            ? initialToken
            : await GetOrRefreshBlueskyTokenAsync(userId, false, ct);
        if (string.IsNullOrEmpty(token))
        {
            return (false, null, null);
        }

        ProxyResponse prefResponse = null!;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            prefResponse = await _xrpcProxy.ProxyRequestAsync(
                did, "app.bsky.actor.getPreferences",
                new Dictionary<string, string?>(), token, userId: userId, ct: ct);

            if (prefResponse.Success) break;

            bool isExpiredToken = prefResponse.StatusCode == 401 ||
                (prefResponse.StatusCode == 400 && prefResponse.Content.Contains("ExpiredToken", StringComparison.OrdinalIgnoreCase));

            if (attempt == 0 && isExpiredToken)
            {
                token = await GetOrRefreshBlueskyTokenAsync(userId, forceRefresh: true, ct: ct) ?? token;
            }
            else
            {
                break;
            }
        }

        if (!prefResponse.Success || string.IsNullOrWhiteSpace(prefResponse.Content))
        {
            return (false, token, null);
        }

        try
        {
            var rootNode = JsonNode.Parse(prefResponse.Content)?.AsObject();
            var prefsNode = rootNode?["preferences"]?.AsArray();
            return prefsNode != null ? (true, token, prefsNode) : (false, token, null);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[UserService] Failed to parse ATProto preferences JSON for {UserId}", userId);
            return (false, token, null);
        }
    }

    public async Task<UserSetting> SyncSettingsFromAtProtoAsync(Guid userId, string? token = null, CancellationToken ct = default)
    {
        var settings = await GetSettingsAsync(userId);
        try
        {
            var user = await _unitOfWork.Users.GetByIdAsync(userId);
            if (user == null || string.IsNullOrEmpty(user.Did) || user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(settings.NotificationPreferencesJson))
                {
                    settings.NotificationPreferencesJson = ParseOrBuildNotificationPreferences(settings).ToJsonString();
                    _unitOfWork.UserSettings.Update(settings);
                    await _unitOfWork.CompleteAsync();
                }
                return settings;
            }

            var (success, fetchedToken, prefsArray) = await FetchPreferencesArrayWithRetryAsync(user.Did, userId, token, ct);
            bool dirty = false;
            if (success && prefsArray != null)
            {
                var modelType = typeof(UserSetting);
                foreach (var prefNode in prefsArray)
                {
                    if (prefNode is not JsonObject prefObj) continue;
                    var type = prefObj["$type"]?.GetValue<string>();

                    if (type == "app.bsky.actor.defs#adultContentPref")
                    {
                        if (prefObj["enabled"] is JsonValue enabledVal && enabledVal.TryGetValue<bool>(out var enabled))
                        {
                            if (settings.EnableAdultContent != enabled)
                            {
                                settings.EnableAdultContent = enabled;
                                dirty = true;
                            }
                        }
                    }
                    else if (type == "app.bsky.actor.defs#contentLabelPref")
                    {
                        var labelerDid = prefObj["labelerDid"]?.GetValue<string>();
                        if (!string.IsNullOrEmpty(labelerDid) && !string.Equals(labelerDid, OfficialBskyModerationDid, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var label = prefObj["label"]?.GetValue<string>();
                        var visibility = prefObj["visibility"]?.GetValue<string>();
                        if (string.IsNullOrEmpty(label) || string.IsNullOrEmpty(visibility)) continue;

                        var match = AdultContentLabelMap.FirstOrDefault(m => m.Label == label);
                        if (!string.IsNullOrEmpty(match.PropertyName))
                        {
                            var normalized = NormalizeAtProtoVisibilityToLocal(visibility);
                            var prop = modelType.GetProperty(match.PropertyName);
                            if (prop != null && (prop.GetValue(settings) as string) != normalized)
                            {
                                prop.SetValue(settings, normalized);
                                dirty = true;
                            }
                        }
                    }
                    else if (type == "app.bsky.actor.defs#postInteractionSettingsPref")
                    {
                        var allowRulesNode = prefObj["threadgateAllowRules"];
                        string mappedReply;
                        if (allowRulesNode == null)
                        {
                            mappedReply = "anyone";
                        }
                        else if (allowRulesNode is JsonArray rulesArr)
                        {
                            if (rulesArr.Count == 0)
                            {
                                mappedReply = "nobody";
                            }
                            else
                            {
                                var parts = new List<string>();
                                foreach (var rule in rulesArr)
                                {
                                    if (rule is not JsonObject ruleObj) continue;
                                    var ruleType = ruleObj["$type"]?.GetValue<string>();
                                    if (ruleType == "app.bsky.feed.threadgate#mentionRule") parts.Add("mentioned");
                                    else if (ruleType == "app.bsky.feed.threadgate#followingRule") parts.Add("following");
                                    else if (ruleType == "app.bsky.feed.threadgate#followerRule") parts.Add("followers");
                                    else if (ruleType == "app.bsky.feed.threadgate#listRule")
                                    {
                                        var listUri = ruleObj["list"]?.GetValue<string>();
                                        if (!string.IsNullOrEmpty(listUri)) parts.Add($"list:{listUri}");
                                    }
                                }
                                mappedReply = parts.Count > 0 ? string.Join(",", parts) : "anyone";
                            }
                        }
                        else
                        {
                            mappedReply = "anyone";
                        }

                        if (settings.DefaultReplyRestriction != mappedReply)
                        {
                            settings.DefaultReplyRestriction = mappedReply;
                            dirty = true;
                        }

                        if (prefObj["postgateEmbeddingRules"] is JsonArray embedRulesArr)
                        {
                            bool allowQuotes = !embedRulesArr.Any(r =>
                                r is JsonObject rObj && rObj["$type"]?.GetValue<string>() == "app.bsky.feed.postgate#disableRule");
                            if (settings.DefaultAllowQuotes != allowQuotes)
                            {
                                settings.DefaultAllowQuotes = allowQuotes;
                                dirty = true;
                            }
                        }
                    }
                }
            }

            if (dirty)
            {
                _unitOfWork.UserSettings.Update(settings);
                await _unitOfWork.CompleteAsync();
            }

            await SyncNotificationPreferencesFromAtProtoAsync(user, settings, fetchedToken ?? token, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "[UserService] Failed to sync moderation preferences from ATProto for {UserId}", userId);
        }

        return settings;
    }

    public async Task<bool> PushSettingsToAtProtoAsync(Guid userId, UserSetting settings, UserSettingDto changedFields, CancellationToken ct = default)
    {
        try
        {
            var user = await _unitOfWork.Users.GetByIdAsync(userId);
            if (user == null || string.IsNullOrEmpty(user.Did) || user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var (success, token, prefsArray) = await FetchPreferencesArrayWithRetryAsync(user.Did, userId, null, ct);
            if (!success || string.IsNullOrEmpty(token) || prefsArray == null)
            {
                return false;
            }

            if (changedFields.EnableAdultContent.HasValue)
            {
                var adultPref = prefsArray.OfType<JsonObject>()
                    .FirstOrDefault(p => p["$type"]?.GetValue<string>() == "app.bsky.actor.defs#adultContentPref");
                if (adultPref == null)
                {
                    adultPref = new JsonObject { ["$type"] = "app.bsky.actor.defs#adultContentPref" };
                    prefsArray.Add(adultPref);
                }
                adultPref["enabled"] = settings.EnableAdultContent ?? false;
            }

            var dtoType = typeof(UserSettingDto);
            foreach (var (label, propName) in AdultContentLabelMap)
            {
                var changedVal = dtoType.GetProperty(propName)?.GetValue(changedFields) as string;
                if (changedVal == null) continue;

                var atVisibility = NormalizeLocalVisibilityToAtProto(changedVal);
                var existing = prefsArray.OfType<JsonObject>().FirstOrDefault(p =>
                    p["$type"]?.GetValue<string>() == "app.bsky.actor.defs#contentLabelPref" &&
                    p["label"]?.GetValue<string>() == label &&
                    string.IsNullOrEmpty(p["labelerDid"]?.GetValue<string>()));

                if (existing == null)
                {
                    existing = new JsonObject
                    {
                        ["$type"] = "app.bsky.actor.defs#contentLabelPref",
                        ["label"] = label
                    };
                    prefsArray.Add(existing);
                }
                existing["visibility"] = atVisibility;
            }

            if (changedFields.DefaultReplyRestriction != null || changedFields.DefaultAllowQuotes.HasValue)
            {
                var interactionPref = prefsArray.OfType<JsonObject>()
                    .FirstOrDefault(p => p["$type"]?.GetValue<string>() == "app.bsky.actor.defs#postInteractionSettingsPref");
                if (interactionPref == null)
                {
                    interactionPref = new JsonObject { ["$type"] = "app.bsky.actor.defs#postInteractionSettingsPref" };
                    prefsArray.Add(interactionPref);
                }

                var restriction = settings.DefaultReplyRestriction ?? "anyone";
                if (string.Equals(restriction, "anyone", StringComparison.OrdinalIgnoreCase))
                {
                    interactionPref.Remove("threadgateAllowRules");
                }
                else if (string.Equals(restriction, "nobody", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(restriction, "none", StringComparison.OrdinalIgnoreCase))
                {
                    interactionPref["threadgateAllowRules"] = new JsonArray();
                }
                else
                {
                    var rules = new JsonArray();
                    foreach (var part in restriction.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (part == "mentioned")
                            rules.Add(new JsonObject { ["$type"] = "app.bsky.feed.threadgate#mentionRule" });
                        else if (part == "following")
                            rules.Add(new JsonObject { ["$type"] = "app.bsky.feed.threadgate#followingRule" });
                        else if (part == "followers")
                            rules.Add(new JsonObject { ["$type"] = "app.bsky.feed.threadgate#followerRule" });
                        else if (part.StartsWith("list:", StringComparison.OrdinalIgnoreCase))
                        {
                            var listRef = part.Substring(5);
                            if (listRef.StartsWith("at://", StringComparison.OrdinalIgnoreCase))
                            {
                                rules.Add(new JsonObject { ["$type"] = "app.bsky.feed.threadgate#listRule", ["list"] = listRef });
                            }
                            else if (Guid.TryParse(listRef, out var listGuid))
                            {
                                var dbList = await _unitOfWork.Lists.GetByIdAsync(listGuid);
                                if (!string.IsNullOrEmpty(dbList?.Uri))
                                {
                                    rules.Add(new JsonObject { ["$type"] = "app.bsky.feed.threadgate#listRule", ["list"] = dbList.Uri });
                                }
                            }
                        }
                    }
                    interactionPref["threadgateAllowRules"] = rules;
                }

                var embedRules = new JsonArray();
                if (settings.DefaultAllowQuotes == false)
                {
                    embedRules.Add(new JsonObject { ["$type"] = "app.bsky.feed.postgate#disableRule" });
                }
                interactionPref["postgateEmbeddingRules"] = embedRules;
            }

            var putResponse = await _xrpcProxy.ProxyRequestAsync(
                user.Did, "app.bsky.actor.putPreferences",
                new Dictionary<string, string?>(), token,
                method: "POST", body: new { preferences = prefsArray }, userId: userId, ct: ct);

            if (!putResponse.Success &&
                (putResponse.StatusCode == 401 ||
                 (putResponse.StatusCode == 400 && putResponse.Content.Contains("ExpiredToken", StringComparison.OrdinalIgnoreCase))))
            {
                token = await GetOrRefreshBlueskyTokenAsync(userId, forceRefresh: true, ct: ct);
                if (!string.IsNullOrEmpty(token))
                {
                    putResponse = await _xrpcProxy.ProxyRequestAsync(
                        user.Did, "app.bsky.actor.putPreferences",
                        new Dictionary<string, string?>(), token,
                        method: "POST", body: new { preferences = prefsArray }, userId: userId, ct: ct);
                }
            }

            if (!putResponse.Success)
            {
                _logger.LogWarning("[UserService] Failed to push preferences to ATProto for {UserId}: {Status} {Content}",
                    userId, putResponse.StatusCode, putResponse.Content);
            }
            return putResponse.Success;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "[UserService] Error pushing moderation preferences to ATProto for {UserId}", userId);
            return false;
        }
    }

    private static readonly (string AtKey, string NotifyProp, string PushProp, string InAppProp, bool Filterable)[] NotificationCategoryMap =
    {
        ("like", nameof(UserSetting.NotifyLikes), nameof(UserSetting.PushNotifyLikes), nameof(UserSetting.InAppNotifyLikes), true),
        ("follow", nameof(UserSetting.NotifyFollowers), nameof(UserSetting.PushNotifyFollowers), nameof(UserSetting.InAppNotifyFollowers), true),
        ("reply", nameof(UserSetting.NotifyReplies), nameof(UserSetting.PushNotifyReplies), nameof(UserSetting.InAppNotifyReplies), true),
        ("mention", nameof(UserSetting.NotifyMentions), nameof(UserSetting.PushNotifyMentions), nameof(UserSetting.InAppNotifyMentions), true),
        ("quote", nameof(UserSetting.NotifyQuotes), nameof(UserSetting.PushNotifyQuotes), nameof(UserSetting.InAppNotifyQuotes), true),
        ("repost", nameof(UserSetting.NotifyReposts), nameof(UserSetting.PushNotifyReposts), nameof(UserSetting.InAppNotifyReposts), true),
        ("likeViaRepost", nameof(UserSetting.NotifyLikesOfReposts), nameof(UserSetting.PushNotifyLikesOfReposts), nameof(UserSetting.InAppNotifyLikesOfReposts), true),
        ("repostViaRepost", nameof(UserSetting.NotifyRepostsOfReposts), nameof(UserSetting.PushNotifyRepostsOfReposts), nameof(UserSetting.InAppNotifyRepostsOfReposts), true),
        ("subscribedPost", nameof(UserSetting.NotifyActivity), nameof(UserSetting.PushNotifyActivity), nameof(UserSetting.InAppNotifyActivity), false),
        ("starterpackJoined", nameof(UserSetting.NotifyOthers), nameof(UserSetting.PushNotifyOthers), nameof(UserSetting.InAppNotifyOthers), false)
    };

    private static JsonObject ParseOrBuildNotificationPreferences(UserSetting settings)
    {
        JsonObject? prefs = null;
        if (!string.IsNullOrWhiteSpace(settings.NotificationPreferencesJson))
        {
            try
            {
                prefs = JsonNode.Parse(settings.NotificationPreferencesJson) as JsonObject;
            }
            catch { prefs = null; }
        }
        prefs ??= new JsonObject();

        var modelType = typeof(UserSetting);
        foreach (var (atKey, notifyProp, pushProp, inAppProp, filterable) in NotificationCategoryMap)
        {
            if (prefs[atKey] is not JsonObject entry)
            {
                bool master = (modelType.GetProperty(notifyProp)?.GetValue(settings) as bool?) ?? true;
                bool push = master && ((modelType.GetProperty(pushProp)?.GetValue(settings) as bool?) ?? true);
                bool list = master && ((modelType.GetProperty(inAppProp)?.GetValue(settings) as bool?) ?? true);
                entry = new JsonObject
                {
                    ["list"] = list,
                    ["push"] = push
                };
                if (filterable) entry["include"] = "all";
                prefs[atKey] = entry;
            }
        }

        if (prefs["chat"] is not JsonObject)
        {
            prefs["chat"] = new JsonObject
            {
                ["include"] = "all",
                ["push"] = true
            };
        }
        if (prefs["chatRequest"] is not JsonObject)
        {
            prefs["chatRequest"] = new JsonObject
            {
                ["include"] = "all",
                ["push"] = true
            };
        }

        return prefs;
    }

    private static JsonObject MergeNotificationPreferences(UserSetting settings, UserSettingDto request, JsonObject? incomingPatch)
    {
        var prefs = ParseOrBuildNotificationPreferences(settings);
        var modelType = typeof(UserSetting);
        var dtoType = typeof(UserSettingDto);

        // Apply any flat DTO boolean changes to the JSON structure
        foreach (var (atKey, notifyProp, pushProp, inAppProp, filterable) in NotificationCategoryMap)
        {
            var entry = (prefs[atKey] as JsonObject) ?? new JsonObject();
            var reqNotify = dtoType.GetProperty(notifyProp)?.GetValue(request) as bool?;
            var reqPush = dtoType.GetProperty(pushProp)?.GetValue(request) as bool?;
            var reqInApp = dtoType.GetProperty(inAppProp)?.GetValue(request) as bool?;

            if (reqPush.HasValue) entry["push"] = reqPush.Value;
            if (reqInApp.HasValue) entry["list"] = reqInApp.Value;
            if (reqNotify.HasValue && !reqNotify.Value)
            {
                entry["push"] = false;
                entry["list"] = false;
            }
            if (filterable && entry["include"] == null) entry["include"] = "all";
            prefs[atKey] = entry;
        }

        // Apply rich incoming JSON patch and keep flat UserSetting columns synchronized
        if (incomingPatch != null)
        {
            foreach (var kv in incomingPatch)
            {
                if (kv.Value is not JsonObject patchEntry) continue;
                var target = (prefs[kv.Key] as JsonObject) ?? new JsonObject();
                foreach (var prop in patchEntry)
                {
                    target[prop.Key] = prop.Value?.DeepClone();
                }
                prefs[kv.Key] = target;
            }
        }

        foreach (var (atKey, notifyProp, pushProp, inAppProp, _) in NotificationCategoryMap)
        {
            if (prefs[atKey] is not JsonObject entry) continue;
            bool listVal = entry["list"]?.GetValue<bool>() ?? true;
            bool pushVal = entry["push"]?.GetValue<bool>() ?? true;
            modelType.GetProperty(inAppProp)?.SetValue(settings, listVal);
            modelType.GetProperty(pushProp)?.SetValue(settings, pushVal);
            modelType.GetProperty(notifyProp)?.SetValue(settings, listVal || pushVal);
        }

        return prefs;
    }

    private async Task SyncNotificationPreferencesFromAtProtoAsync(User user, UserSetting settings, string? token, CancellationToken ct)
    {
        try
        {
            token = !string.IsNullOrEmpty(token)
                ? token
                : await GetOrRefreshBlueskyTokenAsync(user.Id, false, ct);
            if (string.IsNullOrEmpty(token)) return;

            var prefsObj = ParseOrBuildNotificationPreferences(settings);
            var originalJson = settings.NotificationPreferencesJson;
            bool changed = string.IsNullOrWhiteSpace(originalJson);

            var socialResp = await _xrpcProxy.ProxyRequestAsync(
                user.Did!, "app.bsky.notification.getPreferences",
                new Dictionary<string, string?>(), token, userId: user.Id, ct: ct);

            if (socialResp.Success && !string.IsNullOrWhiteSpace(socialResp.Content))
            {
                var doc = JsonNode.Parse(socialResp.Content) as JsonObject;
                if (doc?["preferences"] is JsonObject remotePrefs)
                {
                    foreach (var kv in remotePrefs)
                    {
                        if (kv.Value is not JsonObject remoteEntry) continue;
                        if (kv.Key == "chat" && remoteEntry["include"]?.GetValue<string>() == "accepted" &&
                            prefsObj["chat"]?["include"]?.GetValue<string>() == "follows")
                        {
                            // Preserve granular chat "follows" when app.bsky returns coarsened "accepted"
                            var existingChat = prefsObj["chat"]!.AsObject();
                            existingChat["push"] = remoteEntry["push"]?.GetValue<bool>() ?? true;
                            continue;
                        }
                        prefsObj[kv.Key] = remoteEntry.DeepClone();
                    }
                    changed = true;
                }
            }

            // Also fetch chat.bsky.notification.getPreferences (chat + chatRequest) if supported
            var chatResp = await _xrpcProxy.ProxyRequestAsync(
                user.Did!, "chat.bsky.notification.getPreferences",
                new Dictionary<string, string?>(), token, userId: user.Id, ct: ct);

            if (chatResp.Success && !string.IsNullOrWhiteSpace(chatResp.Content))
            {
                var chatDoc = JsonNode.Parse(chatResp.Content) as JsonObject;
                if (chatDoc?["preferences"] is JsonObject chatRemotePrefs)
                {
                    if (chatRemotePrefs["chat"] is JsonObject chatPref)
                    {
                        prefsObj["chat"] = chatPref.DeepClone();
                        changed = true;
                    }
                    if (chatRemotePrefs["chatRequest"] is JsonObject chatReqPref)
                    {
                        prefsObj["chatRequest"] = chatReqPref.DeepClone();
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                var modelType = typeof(UserSetting);
                foreach (var (atKey, notifyProp, pushProp, inAppProp, _) in NotificationCategoryMap)
                {
                    if (prefsObj[atKey] is not JsonObject entry) continue;
                    bool listVal = entry["list"]?.GetValue<bool>() ?? true;
                    bool pushVal = entry["push"]?.GetValue<bool>() ?? true;
                    modelType.GetProperty(inAppProp)?.SetValue(settings, listVal);
                    modelType.GetProperty(pushProp)?.SetValue(settings, pushVal);
                    modelType.GetProperty(notifyProp)?.SetValue(settings, listVal || pushVal);
                }

                var serialized = prefsObj.ToJsonString();
                if (!string.Equals(serialized, originalJson, StringComparison.Ordinal))
                {
                    settings.NotificationPreferencesJson = serialized;
                    _unitOfWork.UserSettings.Update(settings);
                    await _unitOfWork.CompleteAsync();
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "[UserService] Failed to sync notification preferences from ATProto for {UserId}", user.Id);
        }
    }

    private async Task PushNotificationPreferencesToAtProtoAsync(
        Guid userId, UserSetting settings, UserSettingDto request, JsonObject prefsObj, CancellationToken ct = default)
    {
        try
        {
            var user = await _unitOfWork.Users.GetByIdAsync(userId);
            if (user == null || string.IsNullOrEmpty(user.Did) || user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var token = await GetOrRefreshBlueskyTokenAsync(userId, false, ct);
            if (string.IsNullOrEmpty(token)) return;

            var dtoType = typeof(UserSettingDto);
            JsonObject? incomingPatch = request.NotificationPreferences.HasValue &&
                                        request.NotificationPreferences.Value.ValueKind == JsonValueKind.Object
                ? JsonNode.Parse(request.NotificationPreferences.Value.GetRawText()) as JsonObject
                : null;

            var v2Body = new JsonObject();
            foreach (var (atKey, notifyProp, pushProp, inAppProp, filterable) in NotificationCategoryMap)
            {
                bool touched = (incomingPatch != null && incomingPatch.ContainsKey(atKey)) ||
                               dtoType.GetProperty(notifyProp)?.GetValue(request) != null ||
                               dtoType.GetProperty(pushProp)?.GetValue(request) != null ||
                               dtoType.GetProperty(inAppProp)?.GetValue(request) != null;
                if (!touched || prefsObj[atKey] is not JsonObject entry) continue;

                var prefItem = new JsonObject
                {
                    ["list"] = entry["list"]?.GetValue<bool>() ?? true,
                    ["push"] = entry["push"]?.GetValue<bool>() ?? true
                };
                if (filterable)
                {
                    prefItem["include"] = entry["include"]?.GetValue<string>() ?? "all";
                }
                v2Body[atKey] = prefItem;

                if (atKey == "starterpackJoined")
                {
                    v2Body["verified"] = new JsonObject { ["list"] = prefItem["list"]!.GetValue<bool>(), ["push"] = prefItem["push"]!.GetValue<bool>() };
                    v2Body["unverified"] = new JsonObject { ["list"] = prefItem["list"]!.GetValue<bool>(), ["push"] = prefItem["push"]!.GetValue<bool>() };
                }
            }

            bool chatTouched = incomingPatch != null && (incomingPatch.ContainsKey("chat") || incomingPatch.ContainsKey("chatRequest"));
            if (chatTouched && prefsObj["chat"] is JsonObject chatEntry)
            {
                var inc = chatEntry["include"]?.GetValue<string>() ?? "all";
                v2Body["chat"] = new JsonObject
                {
                    ["include"] = inc == "all" ? "all" : "accepted",
                    ["push"] = chatEntry["push"]?.GetValue<bool>() ?? true
                };
            }

            if (v2Body.Count > 0)
            {
                await _xrpcProxy.ProxyRequestAsync(
                    user.Did, "app.bsky.notification.putPreferencesV2",
                    new Dictionary<string, string?>(), token,
                    method: "POST", body: v2Body, userId: userId, ct: ct);
            }

            if (chatTouched)
            {
                var chatBody = new JsonObject();
                if (incomingPatch!.ContainsKey("chat") && prefsObj["chat"] is JsonObject cObj)
                {
                    chatBody["chat"] = cObj.DeepClone();
                }
                if (incomingPatch.ContainsKey("chatRequest") && prefsObj["chatRequest"] is JsonObject crObj)
                {
                    chatBody["chatRequest"] = crObj.DeepClone();
                }
                if (chatBody.Count > 0)
                {
                    await _xrpcProxy.ProxyRequestAsync(
                        user.Did, "chat.bsky.notification.putPreferences",
                        new Dictionary<string, string?>(), token,
                        method: "POST", body: new { preferences = chatBody }, userId: userId, ct: ct);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "[UserService] Error pushing notification preferences to ATProto for {UserId}", userId);
        }
    }

    public async Task<bool> VerifyDomainAsync(Guid userId, string? handle = null)
    {
        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        if (user == null) return false;

        // In a real app, this would check DNS/HTTP records
        user.Handle = handle;
        user.IsVerified = true;
        _unitOfWork.Users.Update(user);
        await _unitOfWork.CompleteAsync();
        return true;
    }

    public async Task<List<string>> GetSelectedInterestsAsync(Guid userId)
    {
        var user = await _unitOfWork.Users.Query().Include(u => u.Interests).FirstOrDefaultAsync(u => u.Id == userId);
        return user?.Interests.Select(i => i.Name).ToList() ?? new List<string>();
    }

    public async Task SaveSelectedInterestsAsync(Guid userId, List<string> interests)
    {
        var user = await _unitOfWork.Users.Query().Include(u => u.Interests).FirstOrDefaultAsync(u => u.Id == userId);
        if (user != null)
        {
            user.Interests.Clear();
            var allInterests = await _unitOfWork.Interests.Query().ToListAsync();
            foreach (var name in interests)
            {
                var interest = allInterests.FirstOrDefault(i => i.Name == name);
                if (interest != null) user.Interests.Add(interest);
            }
            await _unitOfWork.CompleteAsync();
        }
    }
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<(User?, UserRelationshipStatusDto?)>> _ongoingResolutions = new();
    
    // [FIX] Relationship Synchronization Guard: tracks recent user actions to prevent stale AppView data from overwriting local truth.
    // Key: "viewerId:targetDid", Value: Timestamp of last action
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _recentMutations = new();

    private async Task InvalidateProfileCacheAsync(Guid viewerId, string? did, string? handle)
    {
        if (string.IsNullOrEmpty(did) && string.IsNullOrEmpty(handle)) return;

        var tasks = new List<Task>();
        if (!string.IsNullOrEmpty(did))
        {
            var keyByDid = $"remote_profile_v3:{did}:{viewerId}";
            tasks.Add(_cacheService.RemoveAsync(keyByDid));
            
            // Log mutation for the guard
            _recentMutations[$"{viewerId}:{did.ToLowerInvariant()}"] = DateTime.UtcNow;
            _logger.LogInformation("[RelationshipGuard] Recorded mutation for viewer {ViewerId} -> target {TargetDid}. Grace period active.", viewerId, did);
        }
        
        if (!string.IsNullOrEmpty(handle))
        {
            var keyByHandle = $"remote_profile_v3:{handle}:{viewerId}";
            tasks.Add(_cacheService.RemoveAsync(keyByHandle));
        }

        await Task.WhenAll(tasks);
    }

    public async Task<(User?, UserRelationshipStatusDto?)> ResolveRemoteProfileAsync(string identifier, string? token = null, Guid? viewerId = null)
    {
        if (string.IsNullOrEmpty(identifier)) return (null, null);

        // [PHASE 4 FIX] Use a viewer-aware cache key to prevent relationship status dropout.
        // We also increment the version (v3) to ensure we don't pick up old, broken global cache entries.
        var cacheKey = $"remote_profile_v6:{identifier}:{viewerId ?? Guid.Empty}";
        var cached = await _cacheService.GetAsync<ResolvedProfileResultDto>(cacheKey);
        if (cached != null) return (cached.User, cached.Status);

        // [PHASE 5 FIX] Dedup key MUST be viewer-aware to prevent race conditions where 
        // an unauthenticated request poisons the task result for an authenticated requester.
        var dedupKey = $"{identifier}:{viewerId ?? Guid.Empty}";
        var resolutionTask = _ongoingResolutions.GetOrAdd(dedupKey, _ => ResolveRemoteProfileInternalAsync(identifier, token, viewerId, cacheKey));
        
        try {
            return await resolutionTask;
        } finally {
            _ongoingResolutions.TryRemove(dedupKey, out _);
        }
    }

    private async Task<(User?, UserRelationshipStatusDto?)> ResolveRemoteProfileInternalAsync(string identifier, string? token = null, Guid? viewerId = null, string? cacheKey = null)
    {
        try
        {
            // [PHASE 3] Token Auto-Recovery: fetch token from DB if missing but viewerId is present
            if (string.IsNullOrEmpty(token) && viewerId.HasValue && viewerId != Guid.Empty)
            {
                token = await GetOrRefreshBlueskyTokenAsync(viewerId.Value);
            }

            string baseApiUrl = string.IsNullOrEmpty(token) ? "https://public.api.bsky.app" : "https://api.bsky.app";

            var url = $"{baseApiUrl}/xrpc/app.bsky.actor.getProfile?actor={Uri.EscapeDataString(identifier)}";
            using var client = _httpClientFactory.CreateClient();
            if (!string.IsNullOrEmpty(token))
            {
                client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            }
            
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            HttpResponseMessage response;
            try
            {
                response = await client.GetAsync(url, cts.Token);
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("[ResolveRemoteProfileInternalAsync] Timeout (10s) reached fetching profile for {Actor}.", identifier);
                return (null, null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[ResolveRemoteProfileInternalAsync] Error fetching profile for {Actor}.", identifier);
                return (null, null);
            }

            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized && !string.IsNullOrEmpty(token))
            {
                  // Try one more time with public if private failed — but call Internal directly to avoid dedup deadlock
                  // [PHASE 3] Preserve viewerId so local DB lookups still work during fallback
                  return await ResolveRemoteProfileInternalAsync(identifier, null, viewerId, cacheKey);
            }
            
            if (response.IsSuccessStatusCode)
            {
                var content = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(content);
                var root = doc.RootElement;

                var did = root.GetProperty("did").GetString();
                if (string.IsNullOrEmpty(did)) return (null, null);
                
                did = NormalizeDid(did);
                // Ensure did doesn't contain a dot if it's supposed to be a PLC did
                if (did.StartsWith("did:plc:") && did.Contains(".")) {
                    _logger.LogError("[ResolveRemoteProfileInternalAsync] BSky API returned malformed DID: {Did}", did);
                    return (null, null);
                }

                var profileHandle = root.TryGetProperty("handle", out var hp) ? hp.GetString() : null;
                var deterministicId = CreateDeterministicGuid(did);

                // Build a transient User from the API response so we always have something to return
                // even if the local DB persistence fails
                var transientUser = MapBlueskyActor(root);

                bool isNewUser = false;
                
                try
                {
                    // FIRE AND FORGET: Persist to DB and Cache in the background 
                    // This allows the profile to return to the UI INSTANTLY after receiving the network JSON.
                    _ = Task.Run(async () => 
                    {
                        try 
                        {
                            using var scope = _scopeFactory.CreateScope();
                            var db = scope.ServiceProvider.GetRequiredService<BSkyDbContext>();
                            var cache = scope.ServiceProvider.GetRequiredService<ICacheService>();
                            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                            var logger = scope.ServiceProvider.GetRequiredService<ILogger<UserService>>();

                            var user = await db.Users.FirstOrDefaultAsync(u => u.Did == did);
                            var existingWithHandle = !string.IsNullOrEmpty(profileHandle)
                                ? await db.Users.FirstOrDefaultAsync(u => u.Handle == profileHandle && u.Did != did)
                                : null;

                            bool isNew = (user == null);
                            if (isNew)
                            {
                                if (existingWithHandle != null)
                                {
                                    existingWithHandle.Handle = $"{existingWithHandle.Handle}_{Guid.NewGuid():N}_old";
                                    db.Users.Update(existingWithHandle);
                                }

                                var baseUsername = profileHandle?.Split('.')[0] ?? did.Replace("did:plc:", "").Replace("did:", "");
                                var username = $"{baseUsername}_{Guid.NewGuid().ToString("N").Substring(0, 8)}";
                                if (username.Length > 250) username = username.Substring(0, 250);

                                user = new User
                                {
                                    Id = deterministicId,
                                    Did = did,
                                    Username = username,
                                    CreatedAt = DateTime.UtcNow,
                                    PasswordHash = "REMOTE_USER",
                                    Salt = "REMOTE_USER",
                                    Email = $"{did}@remote.bsky.social"
                                };
                                await db.Users.AddAsync(user);
                            }
                            else if (existingWithHandle != null && existingWithHandle.Id != user.Id)
                            {
                                existingWithHandle.Handle = $"{existingWithHandle.Handle}_{Guid.NewGuid():N}_old";
                                db.Users.Update(existingWithHandle);
                            }

                            user.Handle = profileHandle;
                            user.DisplayName = transientUser.DisplayName;
                            user.Pronouns = transientUser.Pronouns;
                            user.StatusJson = transientUser.StatusJson;
                            user.AvatarUrl = transientUser.AvatarUrl;
                            user.CoverImageUrl = transientUser.CoverImageUrl;
                            user.Bio = transientUser.Bio;
                            user.FollowersCount = transientUser.FollowersCount;
                            user.FollowingCount = transientUser.FollowingCount;
                            user.PostsCount = transientUser.PostsCount;
                            user.IsVerified = true;

                            if (!isNew) db.Users.Update(user);

                            await db.SaveChangesAsync();

                            var existingDbLinks = await db.ProfileLinks
                                .Where(l => l.UserId == user.Id)
                                .ToListAsync();
                            if (existingDbLinks.Count > 0)
                            {
                                db.ProfileLinks.RemoveRange(existingDbLinks);
                            }

                            foreach (var parsedLink in transientUser.ProfileLinks)
                            {
                                db.ProfileLinks.Add(new ProfileLink
                                {
                                    Id = Guid.NewGuid(),
                                    UserId = user.Id,
                                    Url = parsedLink.Url,
                                    Title = parsedLink.Title,
                                    IconUrl = parsedLink.IconUrl,
                                    SortOrder = parsedLink.SortOrder,
                                    RecordUri = parsedLink.RecordUri,
                                    RecordCid = parsedLink.RecordCid,
                                    CreatedAt = DateTime.UtcNow
                                });
                            }

                            await db.SaveChangesAsync();

                            // Sync relationships in background if needed
                            if (viewerId.HasValue && root.TryGetProperty("viewer", out var viewerProp))
                            {
                                var userService = scope.ServiceProvider.GetRequiredService<IUserService>();
                                await userService.SyncRelationshipStatusWithAtProtoAsync(viewerId.Value, user, viewerProp.Clone());
                            }
                        }
                        catch (Exception ex)
                        {
                             // Log and ignore background persistence errors to prevent request crashes
                             using var errScope = _scopeFactory.CreateScope();
                             var logger = errScope.ServiceProvider.GetRequiredService<ILogger<UserService>>();
                             logger.LogWarning(ex, "[BackgroundPersist] Failed to save remote profile {Actor}", identifier);
                        }
                    });

                    // 2026-05-13: BLEND WITH LOCAL STATUS
                    // The remote AppView (viewer property) can be stale for several seconds after an action.
                    // We must blend it with our local DB truth to ensure the UI updates immediately.
                    UserRelationshipStatusDto? status = null;
                    if (root.TryGetProperty("viewer", out var vProp)) status = BuildInteractionStatusFromViewer(vProp);

                    if (viewerId.HasValue)
                    {
                        // [PHASE 2 FIX] Ensure we use the authoritative local database ID for relationship lookups.
                        // transientUser.Id is deterministic MD5 by default, but existing users might have random GUIDs.
                        var localUser = await _unitOfWork.Users.Query().FirstOrDefaultAsync(u => u.Did == did);
                        if (localUser != null)
                        {
                            transientUser.Id = localUser.Id;
                        }

                        var localFollow = await _unitOfWork.Follows.GetAsync(viewerId.Value, transientUser.Id);
                        var localBlock = await _unitOfWork.Blocks.Query()
                            .FirstOrDefaultAsync(b => b.UserId == viewerId.Value && b.BlockedUserId == transientUser.Id);
                        var localMute = await _unitOfWork.Mutes.IsMutedAsync(viewerId.Value, transientUser.Id);

                        if (status == null)
                        {
                            status = new UserRelationshipStatusDto(
                                IsFollowing: localFollow != null,
                                IsFollowedBy: false, // We don't track incoming follows locally for all remote users yet
                                IsBlocking: localBlock != null,
                                IsBlockedBy: false,
                                IsMuted: localMute,
                                FollowingReference: localFollow?.Uri,
                                BlockingReference: localBlock?.Uri
                            );
                        }
                        else
                        {
                            // [FIX] Relationship Synchronization Guard:
                            // If a mutation was recently performed in our UI, our local DB is the absolute truth.
                            // This prevents stale AppView results from showing "Follow" after an unfollow, or vice versa.
                            bool isRecentMutation = _recentMutations.TryGetValue($"{viewerId.Value}:{did.ToLowerInvariant()}", out var lastM) && (DateTime.UtcNow - lastM < TimeSpan.FromSeconds(60));

                            if (isRecentMutation)
                            {
                                 _logger.LogInformation("[RelationshipGuard] Applying authoritative Local Truth for {TargetDid} (viewer {ViewerId}) due to recent mutation.", did, viewerId.Value);
                            }

                            // Override remote status with local truth (Local DB wins for immediate status)
                            status = status with
                            {
                                IsFollowing = isRecentMutation ? (localFollow != null) : (localFollow != null || status.IsFollowing),
                                IsBlocking = isRecentMutation ? (localBlock != null) : (localBlock != null || status.IsBlocking),
                                IsMuted = isRecentMutation ? localMute : (localMute || status.IsMuted),
                                FollowingReference = localFollow?.Uri ?? status.FollowingReference,
                                BlockingReference = localBlock?.Uri ?? status.BlockingReference
                            };
                        }
                    }

                    // [PHASE 4] Update the background cache with the blended status before returning (as fallback)
                    if (!string.IsNullOrEmpty(cacheKey))
                    {
                        var _ = _cacheService.SetAsync(cacheKey, new ResolvedProfileResultDto { User = transientUser, Status = status }, TimeSpan.FromMinutes(15));
                    }

                    return (transientUser, status);
                }
                catch (Exception dbEx)
                {
                    var fullDbEx = dbEx.Message;
                    if (dbEx.InnerException != null) fullDbEx += " || " + dbEx.InnerException.Message;
                    
                    _logger.LogWarning(dbEx, "[ResolveRemoteProfileAsync] DB persistence failed for {Actor}. Error: {Msg}", identifier, dbEx.Message);

                    transientUser.Bio = "DB ERROR: " + fullDbEx;
                    
                    var existingUser = await _unitOfWork.Users.GetByDidAsync(did);
                    if (existingUser != null)
                    {
                        return (existingUser, null);
                    }

                    return (transientUser, null);
                }
            }
            return (null, null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error resolving remote profile for {Actor}", identifier);
            return (null, null);
        }
    }

    public async Task<User?> GetProfileByDidAsync(string did)
    {
        return await _unitOfWork.Users.Query()
            .Include(u => u.ProfileLinks)
            .FirstOrDefaultAsync(u => u.Did == did);
    }

    // --- Interaction Implementation ---
    public async Task<bool> IsFollowingAsync(Guid followerId, Guid followingId) => await _unitOfWork.Follows.IsFollowingAsync(followerId, followingId);
    public async Task<bool> IsBlockedAsync(Guid userId, Guid targetUserId) => await _unitOfWork.Blocks.IsBlockedAsync(userId, targetUserId);
    public async Task<bool> IsBlockedByAsync(Guid userId, Guid targetUserId) => await _unitOfWork.Blocks.IsBlockedAsync(targetUserId, userId);
    public async Task<bool> IsMutedAsync(Guid userId, Guid targetUserId) => await _unitOfWork.Mutes.IsMutedAsync(userId, targetUserId);

    public async Task<(List<User> Users, string? Cursor)> GetFollowingAsync(string actor, int limit = 50, string? cursor = null, Guid? viewerId = null)
    {
        User? user = null;
        if (Guid.TryParse(actor, out var targetUserId))
            user = await GetUserByIdAsync(targetUserId);

        if (user == null && actor.StartsWith("did:"))
            user = await GetUserByDidAsync(actor);

        if (user == null)
            user = await GetUserByHandleAsync(actor);

        if (user == null)
            user = (await ResolveRemoteProfileAsync(actor, viewerId: viewerId)).Item1;

        if (user == null) return (new List<User>(), null);

        // Identify if this is a remote ATProto user (Bluesky) vs a local-only user
        bool isRemoteATProto = !string.IsNullOrEmpty(user.Did) && !(user.Handle?.EndsWith($".{_config["DomainName"]}") ?? false);
        
        if (isRemoteATProto)
        {
            _logger.LogInformation("[GetFollowingAsync] Triggering remote fetch for {Actor}", actor);
            return await GetRemoteFollowingAsync(user.Did, limit, cursor, viewerId);
        }

        var skip = int.TryParse(cursor, out var parsedSkip) ? Math.Max(parsedSkip, 0) : 0;
        var follows = await _unitOfWork.Follows.GetFollowingAsync(user.Id, skip, limit + 1);
        var hasMore = follows.Count > limit;
        var page = hasMore ? follows.Take(limit).ToList() : follows;
        var nextCursor = hasMore ? (skip + limit).ToString() : null;

        return (page.Select(f => f.Following).ToList(), nextCursor);
    }

    public async Task<(List<User> Users, string? Cursor)> GetFollowersAsync(string actor, int limit = 50, string? cursor = null, Guid? viewerId = null)
    {
        User? user = null;
        if (Guid.TryParse(actor, out var targetUserId))
            user = await GetUserByIdAsync(targetUserId);

        if (user == null && actor.StartsWith("did:"))
            user = await GetUserByDidAsync(actor);

        if (user == null)
            user = await GetUserByHandleAsync(actor);

        if (user == null)
            user = (await ResolveRemoteProfileAsync(actor, viewerId: viewerId)).Item1;

        if (user == null) return (new List<User>(), null);

        bool isRemoteATProto = !string.IsNullOrEmpty(user.Did) && !(user.Handle?.EndsWith($".{_config["DomainName"]}") ?? false);
        
        if (isRemoteATProto)
        {
            return await GetRemoteFollowersAsync(user.Did, limit, cursor, viewerId);
        }

        var skip = int.TryParse(cursor, out var parsedSkip) ? Math.Max(parsedSkip, 0) : 0;
        var follows = await _unitOfWork.Follows.GetFollowersAsync(user.Id, skip, limit + 1);
        var hasMore = follows.Count > limit;
        var page = hasMore ? follows.Take(limit).ToList() : follows;
        var nextCursor = hasMore ? (skip + limit).ToString() : null;

        return (page.Select(f => f.Follower).ToList(), nextCursor);
    }

    public async Task<(List<UserDto> Users, string? Cursor)> GetRemoteFollowingDtosAsync(string actor, int limit = 50, string? cursor = null, Guid? viewerId = null, bool shallow = false)
    {
        return await GetRemoteGraphDtosAsync(actor, limit, cursor, viewerId, "app.bsky.graph.getFollows", "follows", shallow);
    }

    public async Task<(List<UserDto> Users, string? Cursor)> GetRemoteFollowersDtosAsync(string actor, int limit = 50, string? cursor = null, Guid? viewerId = null, bool shallow = false)
    {
        return await GetRemoteGraphDtosAsync(actor, limit, cursor, viewerId, "app.bsky.graph.getFollowers", "followers", shallow);
    }

    private async Task<List<UserDto>> MapUsersToDtosAsync(List<User> users, Guid? viewerId)
    {
        var statuses = viewerId.HasValue
            ? await GetInteractionStatusesAsync(viewerId.Value, users.Select(user => user.Id), refreshRemote: false)
            : new Dictionary<Guid, UserRelationshipStatusDto>();

        return users.Select(user =>
        {
            statuses.TryGetValue(user.Id, out var status);

            return new UserDto(
                user.Id,
                user.Username,
                user.Handle,
                user.Email,
                user.DisplayName,
                user.AvatarUrl,
                user.CoverImageUrl,
                user.Bio,
                user.Location,
                user.Website,
                user.DateOfBirth,
                user.FollowersCount,
                user.FollowingCount,
                user.PostsCount,
                user.Role,
                null,
                user.IsVerified,
                user.Did,
                status?.FollowingReference
            )
            {
                IsFollowing = status?.IsFollowing,
                IsFollowedBy = status?.IsFollowedBy,
                IsBlocking = status?.IsBlocking,
                IsBlockedBy = status?.IsBlockedBy,
                BlockingReference = status?.BlockingReference,
                IsMuted = status?.IsMuted,
            };
        }).ToList();
    }

    private async Task<(List<UserDto> Users, string? Cursor)> GetRemoteGraphDtosAsync(
        string actor,
        int limit,
        string? cursor,
        Guid? viewerId,
        string endpoint,
        string arrayProperty,
        bool shallow = false)
    {
        var (targetUser, _) = await ResolveRemoteProfileAsync(actor, viewerId: viewerId);
        if (targetUser == null) targetUser = await GetUserByHandleAsync(actor);
        if (targetUser == null) targetUser = await GetUserByDidAsync(actor);

        var targetDid = targetUser?.Did ?? actor;
        if (string.IsNullOrWhiteSpace(targetDid))
        {
            return (new List<UserDto>(), null);
        }

        async Task<HttpResponseMessage?> SendRequestAsync(string baseApiUrl, string? token)
        {
            var url = $"{baseApiUrl}/xrpc/{endpoint}?actor={Uri.EscapeDataString(targetDid)}&limit={limit}";
            if (!string.IsNullOrWhiteSpace(cursor))
            {
                url += $"&cursor={Uri.EscapeDataString(cursor)}";
            }

            _logger.LogInformation("[GetRemoteGraphDtosAsync] Requesting: {Url} (Auth: {HasAuth})", url, !string.IsNullOrWhiteSpace(token));

            var client = _httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone-Backend");
            if (!string.IsNullOrWhiteSpace(token))
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            return await client.GetAsync(url);
        }

        var token = viewerId.HasValue ? await GetOrRefreshBlueskyTokenAsync(viewerId.Value) : null;
        var response = await SendRequestAsync("https://public.api.bsky.app", null);
        string? content = null;

        // If public API returns no data or fails, and we have a token, try the authenticated API
        bool hasNoData = response == null || !response.IsSuccessStatusCode;
        
        if (!hasNoData && response != null)
        {
            content = await response.Content.ReadAsStringAsync();
            try
            {
                using var initialDoc = JsonDocument.Parse(content);
                var root = initialDoc.RootElement;
                if (root.TryGetProperty(arrayProperty, out var list) && list.GetArrayLength() == 0)
                {
                    hasNoData = true; // Signal retry if authenticated
                    _logger.LogInformation("[GetRemoteGraphDtosAsync] Public API returned 0 {ArrayProperty} for {Actor}. Content: {ContentSnippet}", arrayProperty, actor, content.Substring(0, Math.Min(content.Length, 100)));
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[GetRemoteGraphDtosAsync] Failed to parse public API response. Retrying...");
                hasNoData = true;
            }
        }

        if (hasNoData && !string.IsNullOrWhiteSpace(token))
        {
            _logger.LogInformation("[GetRemoteGraphDtosAsync] Public API failed or empty. Retrying {Endpoint} with authenticated API for {Actor}.", endpoint, actor);
            response = await SendRequestAsync("https://api.bsky.app", token);
            content = null; // Clear out the old content so we re-read the new response
        }

        if (response == null || !response.IsSuccessStatusCode)
        {
            if (response != null)
            {
                var errContent = await response.Content.ReadAsStringAsync();
                _logger.LogWarning("[GetRemoteGraphDtosAsync] {Endpoint} failed: {StatusCode} - {ErrContent}", endpoint, response.StatusCode, errContent);
            }
            return (new List<UserDto>(), null);
        }

        if (content == null)
        {
            content = await response.Content.ReadAsStringAsync();
        }
        
        _logger.LogInformation("[GetRemoteGraphDtosAsync] Successful response from {Endpoint} for {Actor}. Items: {ContentSnippet}", endpoint, actor, content.Substring(0, Math.Min(content.Length, 200)));
        using var doc = JsonDocument.Parse(content);
        if (!doc.RootElement.TryGetProperty(arrayProperty, out var actorsProp) || actorsProp.ValueKind != JsonValueKind.Array)
        {
            return (new List<UserDto>(), null);
        }

        var nextCursor = doc.RootElement.TryGetProperty("cursor", out var cursorProp) ? cursorProp.GetString() : null;
        var actorEntries = actorsProp.EnumerateArray().ToList();
        var actorDids = actorEntries
            .Where(actorEntry => actorEntry.TryGetProperty("did", out var didProp) && !string.IsNullOrWhiteSpace(didProp.GetString()))
            .Select(actorEntry => actorEntry.GetProperty("did").GetString()!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (actorDids.Count > 0)
        {
            try
            {
                // await MergeDuplicateUsersBatchAsync(actorDids);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[GetRemoteGraphDtosAsync] Database error during MergeDuplicateUsersBatchAsync. Continuing with remote data.");
            }
        }

        var users = new List<User>();
        var dtos = new List<UserDto>();
        var statusesByDid = new Dictionary<string, UserRelationshipStatusDto>(StringComparer.OrdinalIgnoreCase);
        var stubCache = new Dictionary<string, User>(StringComparer.OrdinalIgnoreCase);

        if (viewerId.HasValue && actorDids.Count > 0)
        {
            try
            {
                statusesByDid = await FetchRemoteInteractionStatusesByDidAsync(viewerId.Value, actorDids);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[GetRemoteGraphDtosAsync] Database error during FetchRemoteInteractionStatusesByDidAsync. Interaction statuses may be missing.");
            }
        }

        foreach (var actorEntry in actorEntries)
        {
            try
            {
                var actorDid = actorEntry.TryGetProperty("did", out var didProp) ? didProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(actorDid))
                {
                    continue;
                }

                UserRelationshipStatusDto? status = null;
                if (actorEntry.TryGetProperty("viewer", out var viewerProp) && viewerProp.ValueKind == JsonValueKind.Object)
                {
                    status = BuildInteractionStatusFromViewer(viewerProp);
                }
                else if (statusesByDid.TryGetValue(actorDid, out var fetchedStatus))
                {
                    status = fetchedStatus;
                }

                User? user = null;
                if (!shallow)
                {
                    try
                    {
                        user = await ResolveStubRemoteProfileAsync(actorEntry, stubCache, viewerId: viewerId, mergeDuplicates: false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "[GetRemoteGraphDtosAsync] Database error during ResolveStubRemoteProfileAsync for {Did}. Falling back to DTO-only mode.", actorDid);
                    }
                }

                if (user == null)
                {
                    dtos.Add(BuildRemoteGraphUserDto(actorEntry, status));
                    continue;
                }

                users.Add(user);
                dtos.Add(BuildRemoteGraphUserDto(user, actorEntry, status));
            }
            catch (Exception ex)
            {
                var actorDid = actorEntry.TryGetProperty("did", out var didProp) ? didProp.GetString() : null;
                _logger.LogWarning(ex, "Skipping remote graph actor {Did} while loading {Endpoint} for {TargetDid}", actorDid, endpoint, targetDid);
                try
                {
                    var actorDidFallback = actorEntry.TryGetProperty("did", out var didFallbackProp) ? didFallbackProp.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(actorDidFallback))
                    {
                        statusesByDid.TryGetValue(actorDidFallback, out var fallbackStatus);
                        dtos.Add(BuildRemoteGraphUserDto(actorEntry, fallbackStatus));
                    }
                }
                catch
                {
                    // Ignore fallback DTO creation failures and keep the rest of the list.
                }
            }
        }

        try
        {
            await _unitOfWork.CompleteAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[GetRemoteGraphDtosAsync] Failed to complete unit of work. Remote users may not be fully cached locally.");
        }

        return (dtos, nextCursor);
    }

    private async Task<Dictionary<string, UserRelationshipStatusDto>> FetchRemoteInteractionStatusesByDidAsync(Guid viewerId, IEnumerable<string> dids)
    {
        var normalizedDids = dids
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!normalizedDids.Any())
        {
            return new Dictionary<string, UserRelationshipStatusDto>(StringComparer.OrdinalIgnoreCase);
        }

        var token = await GetOrRefreshBlueskyTokenAsync(viewerId);
        if (string.IsNullOrWhiteSpace(token))
        {
            return new Dictionary<string, UserRelationshipStatusDto>(StringComparer.OrdinalIgnoreCase);
        }

        using var client = _httpClientFactory.CreateClient();
        client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone-Backend");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var result = new Dictionary<string, UserRelationshipStatusDto>(StringComparer.OrdinalIgnoreCase);

        foreach (var batch in normalizedDids.Chunk(25))
        {
            var url = "https://api.bsky.app/xrpc/app.bsky.actor.getProfiles?" + string.Join("&", batch.Select(d => $"actors={Uri.EscapeDataString(d)}"));

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var response = await client.GetAsync(url, cts.Token);
                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }

                var content = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(content);
                if (!doc.RootElement.TryGetProperty("profiles", out var profilesProp) || profilesProp.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var profile in profilesProp.EnumerateArray())
                {
                    if (!profile.TryGetProperty("did", out var didProp))
                    {
                        continue;
                    }

                    var did = didProp.GetString();
                    if (string.IsNullOrWhiteSpace(did))
                    {
                        continue;
                    }

                    if (profile.TryGetProperty("viewer", out var viewerProp) && viewerProp.ValueKind == JsonValueKind.Object)
                    {
                        result[did] = BuildInteractionStatusFromViewer(viewerProp);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[FetchRemoteInteractionStatusesByDidAsync] Failed to fetch viewer statuses for viewer {ViewerId}", viewerId);
            }
        }

        return result;
    }

    private static UserDto BuildRemoteGraphUserDto(User user, JsonElement actorEntry, UserRelationshipStatusDto? status)
    {
        var handle = actorEntry.TryGetProperty("handle", out var handleProp) ? handleProp.GetString() : user.Handle;
        var displayName = actorEntry.TryGetProperty("displayName", out var displayNameProp) ? displayNameProp.GetString() : user.DisplayName;
        var hasPronouns = actorEntry.TryGetProperty("pronouns", out var pronounsProp);
        var pronouns = hasPronouns ? pronounsProp.GetString() : user.Pronouns;
        var hasStatus = actorEntry.TryGetProperty("status", out _);
        var parsedStatus = hasStatus ? ParseActorStatusFromElement(actorEntry) : DeserializeActorStatus(user.StatusJson);
        var avatar = actorEntry.TryGetProperty("avatar", out var avatarProp) ? avatarProp.GetString() : user.AvatarUrl;
        var description = actorEntry.TryGetProperty("description", out var descriptionProp) ? descriptionProp.GetString() : user.Bio;
        var followersCount = TryGetActorCount(actorEntry, "followersCount") ?? user.FollowersCount;
        var followingCount = TryGetActorCount(actorEntry, "followsCount") ?? TryGetActorCount(actorEntry, "followingCount") ?? user.FollowingCount;
        var postsCount = TryGetActorCount(actorEntry, "postsCount") ?? user.PostsCount;
        var isVerified = actorEntry.TryGetProperty("associated", out var associatedProp)
            ? associatedProp.ValueKind == JsonValueKind.Object
            : user.IsVerified;

        return new UserDto(
            user.Id,
            user.Username,
            handle ?? user.Handle ?? user.Username,
            user.Email,
            displayName ?? user.DisplayName,
            avatar ?? user.AvatarUrl,
            user.CoverImageUrl,
            description ?? user.Bio,
            user.Location,
            user.Website,
            user.DateOfBirth,
            followersCount,
            followingCount,
            postsCount,
            user.Role,
            null,
            isVerified,
            user.Did,
            status?.FollowingReference
        )
        {
            IsFollowing = status?.IsFollowing,
            IsFollowedBy = status?.IsFollowedBy,
            IsBlocking = status?.IsBlocking,
            IsBlockedBy = status?.IsBlockedBy,
            IsMuted = status?.IsMuted,
            BlockingReference = status?.BlockingReference,
            Pronouns = pronouns,
            Status = parsedStatus,
        };
    }

    private static UserDto BuildRemoteGraphUserDto(JsonElement actorEntry, UserRelationshipStatusDto? status)
    {
        var did = actorEntry.TryGetProperty("did", out var didProp) ? didProp.GetString() : null;
        var handle = actorEntry.TryGetProperty("handle", out var handleProp) ? handleProp.GetString() : null;
        var displayName = actorEntry.TryGetProperty("displayName", out var displayNameProp) ? displayNameProp.GetString() : null;
        var pronouns = actorEntry.TryGetProperty("pronouns", out var pronounsProp) ? pronounsProp.GetString() : null;
        var parsedStatus = ParseActorStatusFromElement(actorEntry);
        var avatar = actorEntry.TryGetProperty("avatar", out var avatarProp) ? avatarProp.GetString() : null;
        var description = actorEntry.TryGetProperty("description", out var descriptionProp) ? descriptionProp.GetString() : null;
        var followersCount = TryGetActorCount(actorEntry, "followersCount");
        var followingCount = TryGetActorCount(actorEntry, "followsCount") ?? TryGetActorCount(actorEntry, "followingCount");
        var postsCount = TryGetActorCount(actorEntry, "postsCount");
        var username = !string.IsNullOrWhiteSpace(handle) ? handle.Split('.')[0] : (did ?? Guid.NewGuid().ToString("N"));
        var stableIdSource = did ?? handle ?? username;

        return new UserDto(
            CreateDeterministicGuid(stableIdSource),
            username,
            handle ?? username,
            $"{stableIdSource}@remote.bsky.social",
            displayName ?? handle ?? username,
            avatar,
            null,
            description,
            null,
            null,
            null,
            followersCount,
            followingCount,
            postsCount,
            "user",
            null,
            actorEntry.TryGetProperty("associated", out var associatedProp) && associatedProp.ValueKind == JsonValueKind.Object,
            did,
            status?.FollowingReference
        )
        {
            IsFollowing = status?.IsFollowing,
            IsFollowedBy = status?.IsFollowedBy,
            IsBlocking = status?.IsBlocking,
            IsBlockedBy = status?.IsBlockedBy,
            IsMuted = status?.IsMuted,
            BlockingReference = status?.BlockingReference,
            Pronouns = pronouns,
        };
    }

    private static int? TryGetActorCount(JsonElement actorEntry, string propertyName)
    {
        if (!actorEntry.TryGetProperty(propertyName, out var countProp))
        {
            return null;
        }

        if (countProp.ValueKind == JsonValueKind.Number && countProp.TryGetInt32(out var count))
        {
            return count;
        }

        return null;
    }

    private static Guid CreateDeterministicGuid(string value)
    {
        using var md5 = MD5.Create();
        var bytes = md5.ComputeHash(Encoding.UTF8.GetBytes(value));
        return new Guid(bytes);
    }

    private async Task<(List<User> Users, string? Cursor)> GetRemoteFollowingAsync(string did, int limit, string? cursor, Guid? viewerId = null)
    {
        var cacheKey = $"remote_follows:{did}:{limit}:{cursor}";
        var cached = await _cacheService.GetAsync<RemoteFollowsResult>(cacheKey);
        
        if (cached == null)
        {
            string baseApiUrl = "https://api.bsky.app";
            var token = viewerId.HasValue ? await GetOrRefreshBlueskyTokenAsync(viewerId.Value) : null;
            if (string.IsNullOrEmpty(token)) baseApiUrl = "https://public.api.bsky.app";

            var url = $"{baseApiUrl}/xrpc/app.bsky.graph.getFollows?actor={did}&limit={limit}";
            if (!string.IsNullOrEmpty(cursor)) url += $"&cursor={cursor}";

            using var client = _httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone-Backend");
            if (!string.IsNullOrEmpty(token)) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var response = await client.GetAsync(url, cts.Token);
            if (response.IsSuccessStatusCode)
            {
                var content = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(content);
                var follows = doc.RootElement.GetProperty("follows");
                var nextCursor = doc.RootElement.TryGetProperty("cursor", out var cp) ? cp.GetString() : null;

                var actorEntries = follows.EnumerateArray().ToList();
                var actorDids = actorEntries
                    .Where(actor => actor.TryGetProperty("did", out var didProp) && !string.IsNullOrWhiteSpace(didProp.GetString()))
                    .Select(actor => actor.GetProperty("did").GetString()!)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (actorDids.Count > 0)
                {
                    // await MergeDuplicateUsersBatchAsync(actorDids);
                }

                var users = new List<User>();
                var stubCache = new Dictionary<string, User>(StringComparer.OrdinalIgnoreCase);
                foreach (var actor in actorEntries)
                {
                    try
                    {
                        var u = await ResolveStubRemoteProfileAsync(actor, stubCache, complete: false, viewerId: viewerId, mergeDuplicates: false);
                        if (u != null) users.Add(u);
                    }
                    catch (Exception ex)
                    {
                        var actorDid = actor.TryGetProperty("did", out var didProp) ? didProp.GetString() : null;
                        _logger.LogWarning(ex, "Skipping remote following actor {Did} while loading follows for {TargetDid}", actorDid, did);
                    }
                }

                if (users.Count > 0)
                {
                    await _unitOfWork.CompleteAsync();
                }
                
                cached = new RemoteFollowsResult
                {
                    Users = users,
                    Cursor = nextCursor,
                    Dids = users
                        .Select(u => u.Did)
                        .Where(d => !string.IsNullOrWhiteSpace(d))
                        .Cast<string>()
                        .ToList()
                };
                await _cacheService.SetAsync(cacheKey, cached, TimeSpan.FromMinutes(10));
            }
        }

        if (cached != null)
        {
            if (viewerId.HasValue)
            {
                var cachedDids = cached.Dids
                    .Where(d => !string.IsNullOrWhiteSpace(d))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (!cachedDids.Any())
                {
                    return (cached.Users.Where(u => !string.IsNullOrWhiteSpace(u.Did)).ToList(), cached.Cursor);
                }

                await MergeDuplicateUsersBatchAsync(cachedDids);
                var refreshedUsers = await _unitOfWork.Users.GetByDidsAsync(cachedDids);
                var refreshedMap = refreshedUsers
                    .Where(u => !string.IsNullOrEmpty(u.Did))
                    .GroupBy(u => u.Did.ToLowerInvariant())
                    .ToDictionary(g => g.Key, g => g.OrderBy(u => u.CreatedAt).First());
                var cachedMap = cached.Users
                    .Where(u => !string.IsNullOrEmpty(u.Did))
                    .GroupBy(u => u.Did.ToLowerInvariant())
                    .ToDictionary(g => g.Key, g => g.First());
                var orderedUsers = cachedDids
                    .Where(d => !string.IsNullOrEmpty(d))
                    .Select(d => refreshedMap.GetValueOrDefault(d.ToLowerInvariant()) ?? cachedMap.GetValueOrDefault(d.ToLowerInvariant()))
                    .Where(u => u != null)
                    .Cast<User>()
                    .ToList();
                return (orderedUsers, cached.Cursor);
            }
            return (cached.Users, cached.Cursor);
        }

        return (new List<User>(), null);
    }

    private async Task<(List<User> Users, string? Cursor)> GetRemoteFollowersAsync(string did, int limit, string? cursor, Guid? viewerId = null)
    {
        var cacheKey = $"remote_followers:{did}:{limit}:{cursor}";
        var cached = await _cacheService.GetAsync<RemoteFollowsResult>(cacheKey);

        if (cached == null)
        {
            string baseApiUrl = "https://api.bsky.app";
            var token = viewerId.HasValue ? await GetOrRefreshBlueskyTokenAsync(viewerId.Value) : null;
            if (string.IsNullOrEmpty(token)) baseApiUrl = "https://public.api.bsky.app";

            var url = $"{baseApiUrl}/xrpc/app.bsky.graph.getFollowers?actor={did}&limit={limit}";
            if (!string.IsNullOrEmpty(cursor)) url += $"&cursor={cursor}";

            using var client = _httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone-Backend");
            if (!string.IsNullOrEmpty(token)) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var response = await client.GetAsync(url, cts.Token);
            if (response.IsSuccessStatusCode)
            {
                var content = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(content);
                var followers = doc.RootElement.GetProperty("followers");
                var nextCursor = doc.RootElement.TryGetProperty("cursor", out var cp) ? cp.GetString() : null;

                var actorEntries = followers.EnumerateArray().ToList();
                var actorDids = actorEntries
                    .Where(actor => actor.TryGetProperty("did", out var didProp) && !string.IsNullOrWhiteSpace(didProp.GetString()))
                    .Select(actor => actor.GetProperty("did").GetString()!)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (actorDids.Count > 0)
                {
                    // await MergeDuplicateUsersBatchAsync(actorDids);
                }

                var users = new List<User>();
                var stubCache = new Dictionary<string, User>(StringComparer.OrdinalIgnoreCase);
                foreach (var actor in actorEntries)
                {
                    try
                    {
                        var u = await ResolveStubRemoteProfileAsync(actor, stubCache, complete: false, viewerId: viewerId, mergeDuplicates: false);
                        if (u != null) users.Add(u);
                    }
                    catch (Exception ex)
                    {
                        var actorDid = actor.TryGetProperty("did", out var didProp) ? didProp.GetString() : null;
                        _logger.LogWarning(ex, "Skipping remote follower actor {Did} while loading followers for {TargetDid}", actorDid, did);
                    }
                }

                if (users.Count > 0)
                {
                    await _unitOfWork.CompleteAsync();
                }

                cached = new RemoteFollowsResult
                {
                    Users = users,
                    Cursor = nextCursor,
                    Dids = users
                        .Select(u => u.Did)
                        .Where(d => !string.IsNullOrWhiteSpace(d))
                        .Cast<string>()
                        .ToList()
                };
                await _cacheService.SetAsync(cacheKey, cached, TimeSpan.FromMinutes(10));
            }
        }

        if (cached != null)
        {
            if (viewerId.HasValue)
            {
                var cachedDids = cached.Dids
                    .Where(d => !string.IsNullOrWhiteSpace(d))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (!cachedDids.Any())
                {
                    return (cached.Users.Where(u => !string.IsNullOrWhiteSpace(u.Did)).ToList(), cached.Cursor);
                }

                await MergeDuplicateUsersBatchAsync(cachedDids);
                var refreshedUsers = await _unitOfWork.Users.GetByDidsAsync(cachedDids);
                var refreshedMap = refreshedUsers
                    .Where(u => !string.IsNullOrEmpty(u.Did))
                    .GroupBy(u => u.Did.ToLowerInvariant())
                    .ToDictionary(g => g.Key, g => g.OrderBy(u => u.CreatedAt).First());
                var cachedMap = cached.Users
                    .Where(u => !string.IsNullOrEmpty(u.Did))
                    .GroupBy(u => u.Did.ToLowerInvariant())
                    .ToDictionary(g => g.Key, g => g.First());
                var orderedUsers = cachedDids
                    .Where(d => !string.IsNullOrEmpty(d))
                    .Select(d => refreshedMap.GetValueOrDefault(d.ToLowerInvariant()) ?? cachedMap.GetValueOrDefault(d.ToLowerInvariant()))
                    .Where(u => u != null)
                    .Cast<User>()
                    .ToList();
                return (orderedUsers, cached.Cursor);
            }
            return (cached.Users, cached.Cursor);
        }

        return (new List<User>(), null);
    }

    public async Task<User?> ResolveStubRemoteProfileAsync(JsonElement actorData, Dictionary<string, User> cache, bool complete = true, Guid? viewerId = null, bool mergeDuplicates = true)
    {
        if (!actorData.TryGetProperty("did", out var didProp))
        {
            return null;
        }

        var did = didProp.GetString();
        if (string.IsNullOrEmpty(did)) return null;

        if (cache.TryGetValue(did, out var cached)) return cached;

        if (mergeDuplicates)
        {
            // await MergeDuplicateUsersAsync(did);
        }
        var user = await _unitOfWork.Users.Query()
            .Where(u => u.Did == did)
            .OrderBy(u => u.CreatedAt)
            .FirstOrDefaultAsync();
        var handle = actorData.TryGetProperty("handle", out var handleProp) ? handleProp.GetString() : null;
        var displayName = actorData.TryGetProperty("displayName", out var displayNameProp) ? displayNameProp.GetString() : null;
        var avatar = actorData.TryGetProperty("avatar", out var avatarProp) ? avatarProp.GetString() : null;
        var description = actorData.TryGetProperty("description", out var descriptionProp) ? descriptionProp.GetString() : null;

        if (user == null)
        {
            var username = handle?.Split('.')[0] ?? did;
            user = new User
            {
                Id = CreateDeterministicGuid(did),
                Did = did,
                Username = username,
                CreatedAt = DateTime.UtcNow,
                PasswordHash = "REMOTE_USER",
                Salt = "REMOTE_USER",
                Email = $"{did}@remote.bsky.social"
            };
            await _unitOfWork.Users.AddAsync(user);
        }

        if (!string.IsNullOrWhiteSpace(handle))
        {
            user.Handle = handle;
        }

        if (string.IsNullOrWhiteSpace(user.Username))
        {
            user.Username = handle?.Split('.')[0] ?? did;
        }

        user.DisplayName = displayName;
        if (actorData.TryGetProperty("pronouns", out var pronounsPropSync))
        {
            user.Pronouns = pronounsPropSync.GetString();
        }
        if (actorData.TryGetProperty("status", out _))
        {
            user.StatusJson = SerializeActorStatus(ParseActorStatusFromElement(actorData));
        }
        user.AvatarUrl = avatar;
        user.Bio = description;
        if (actorData.TryGetProperty("followersCount", out var followersCountProp) && followersCountProp.TryGetInt32(out var followersCount))
        {
            user.FollowersCount = followersCount;
        }
        if (actorData.TryGetProperty("followsCount", out var followsCountProp) && followsCountProp.TryGetInt32(out var followingCount))
        {
            user.FollowingCount = followingCount;
        }
        else if (actorData.TryGetProperty("followingCount", out var followingCountProp) && followingCountProp.TryGetInt32(out followingCount))
        {
            user.FollowingCount = followingCount;
        }
        if (actorData.TryGetProperty("postsCount", out var postsCountProp) && postsCountProp.TryGetInt32(out var postsCount))
        {
            user.PostsCount = postsCount;
        }
        user.IsVerified = true;

        _unitOfWork.Users.Update(user);

        if (viewerId.HasValue && actorData.TryGetProperty("viewer", out var viewerProp))
        {
            await SyncRelationshipStatusWithAtProtoAsync(viewerId.Value, user, viewerProp);
        }

        if (complete) await _unitOfWork.CompleteAsync();

        cache[did] = user;
        return user;
    }

    public async Task<UserFollow?> GetFollowAsync(Guid followerId, Guid followingId) => await _unitOfWork.Follows.GetAsync(followerId, followingId);
    public async Task<BlockedAccount?> GetBlockAsync(Guid userId, Guid blockedUserId) => await _unitOfWork.Blocks.Query().FirstOrDefaultAsync(b => b.UserId == userId && b.BlockedUserId == blockedUserId);
    public async Task<MutedByListDto?> GetMutingListAsync(Guid viewerId, Guid targetUserId) => null; // Placeholder
    public async Task<IEnumerable<User>> SearchActorsRemoteAsync(string query, string token, int skip = 0, int take = 20, Guid? viewerId = null)
    {
        try
        {
            using var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(20);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone/1.0");

            string baseUrl = "https://api.bsky.app";
            string? cursor = null;
            var results = new List<User>();
            int fetchedSoFar = 0;
            int maxDepth = 100;

            while (fetchedSoFar < skip + take && fetchedSoFar < maxDepth)
            {
                int limit = Math.Max(take, 25);
                var url = $"{baseUrl}/xrpc/app.bsky.actor.searchActors?q={Uri.EscapeDataString(query)}&limit={limit}";
                if (!string.IsNullOrEmpty(cursor)) url += $"&cursor={Uri.EscapeDataString(cursor)}";

                var response = await client.GetAsync(url);
                if (!response.IsSuccessStatusCode) break;

                var content = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(content);
                var root = doc.RootElement;

                if (root.TryGetProperty("actors", out var actorsArray))
                {
                    var pageActors = actorsArray.EnumerateArray().ToList();
                    if (pageActors.Count == 0) break;

                    foreach (var actorObj in pageActors)
                    {
                        if (fetchedSoFar >= skip && results.Count < take)
                        {
                            var did = actorObj.GetProperty("did").GetString();
                            if (!string.IsNullOrEmpty(did))
                            {
                                // Map remote actor to local User DTO
                                var user = MapBlueskyActor(actorObj);
                                if (user != null) results.Add(user);
                            }
                        }
                        fetchedSoFar++;
                    }

                    if (root.TryGetProperty("cursor", out var cursorProp))
                    {
                        cursor = cursorProp.GetString();
                        if (string.IsNullOrEmpty(cursor)) break;
                    }
                    else break;
                }
                else break;
            }

            return results;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[SearchActorsRemoteAsync] Error searching for {Query}", query);
            return new List<User>();
        }
    }

    private User MapBlueskyActor(JsonElement root)
    {
        var did = root.GetProperty("did").GetString() ?? "";
        var profileHandle = root.TryGetProperty("handle", out var hp) ? hp.GetString() : null;
        var deterministicId = CreateDeterministicGuid(did);

        var user = new User
        {
            Id = deterministicId,
            Did = did,
            Handle = profileHandle,
            Username = profileHandle?.Split('.')[0] ?? did,
            DisplayName = root.TryGetProperty("displayName", out var dn0) ? dn0.GetString() : null,
            Pronouns = root.TryGetProperty("pronouns", out var pr0) ? pr0.GetString() : null,
            StatusJson = SerializeActorStatus(ParseActorStatusFromElement(root)),
            AvatarUrl = root.TryGetProperty("avatar", out var av0) ? av0.GetString() : null,
            CoverImageUrl = root.TryGetProperty("banner", out var bn0) ? bn0.GetString() : null,
            Bio = root.TryGetProperty("description", out var ds0) ? ds0.GetString() : null,
            FollowersCount = root.TryGetProperty("followersCount", out var fc0) && fc0.TryGetInt32(out var fct0) ? fct0 : 0,
            FollowingCount = root.TryGetProperty("followsCount", out var fw0) && fw0.TryGetInt32(out var fwt0) ? fwt0 : 0,
            PostsCount = root.TryGetProperty("postsCount", out var pc0) && pc0.TryGetInt32(out var pct0) ? pct0 : 0,
            IsVerified = true,
            CreatedAt = DateTime.UtcNow,
            PasswordHash = "REMOTE_USER",
            Salt = "REMOTE_USER",
            Email = $"{did}@remote.bsky.social"
        };

        foreach (var parsedLink in ParseProfileLinksFromActorElement(root, deterministicId))
        {
            user.ProfileLinks.Add(parsedLink);
        }

        return user;
    }

    public static List<ProfileLink> ParseProfileLinksFromActorElement(JsonElement root, Guid userId)
    {
        var result = new List<ProfileLink>();
        if (!root.TryGetProperty("links", out var linksProp) || linksProp.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        var sortOrder = 0;
        foreach (var linkEl in linksProp.EnumerateArray())
        {
            if (sortOrder >= 10) break;
            var valueEl = linkEl.TryGetProperty("value", out var nestedVal) && nestedVal.ValueKind == JsonValueKind.Object
                ? nestedVal
                : linkEl;

            var rawUrl = valueEl.TryGetProperty("url", out var urlProp) ? urlProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(rawUrl) ||
                !Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var parsedUrl) ||
                (parsedUrl.Scheme != Uri.UriSchemeHttp && parsedUrl.Scheme != Uri.UriSchemeHttps))
            {
                continue;
            }

            var title = valueEl.TryGetProperty("title", out var titleProp) ? titleProp.GetString()?.Trim() : null;
            if (title != null && title.Length > 64) title = title.Substring(0, 64);

            string? iconUrl = null;
            if (valueEl.TryGetProperty("iconUrl", out var iconUrlProp) && iconUrlProp.ValueKind == JsonValueKind.String)
            {
                iconUrl = iconUrlProp.GetString();
            }
            else if (valueEl.TryGetProperty("icon", out var iconProp) && iconProp.ValueKind == JsonValueKind.String)
            {
                iconUrl = iconProp.GetString();
            }

            result.Add(new ProfileLink
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Url = parsedUrl.AbsoluteUri,
                Title = string.IsNullOrWhiteSpace(title) ? null : title,
                IconUrl = string.IsNullOrWhiteSpace(iconUrl) ? null : iconUrl,
                SortOrder = sortOrder++,
                RecordUri = linkEl.TryGetProperty("uri", out var uriProp) ? uriProp.GetString() : null,
                RecordCid = linkEl.TryGetProperty("cid", out var cidProp) ? cidProp.GetString() : null,
                CreatedAt = DateTime.UtcNow
            });
        }

        return result;
    }
    public async Task<List<MutedWord>> GetMutedWordsAsync(Guid userId, CancellationToken ct = default) => await _unitOfWork.MutedWords.Query()
        .Where(m => m.UserId == userId)
        .OrderByDescending(m => m.CreatedAt)
        .ThenByDescending(m => m.Id)
        .ToListAsync(ct);
    
    public async Task<MutedWord> AddMutedWordAsync(Guid userId, string word, string behavior, string targets = "content", DateTime? expiresAt = null, bool excludeFollowing = false) {
        var normalizedWord = word.Trim();
        var normalizedBehavior = string.Equals(behavior, "warn", StringComparison.OrdinalIgnoreCase) ? "warn" : "hide";
        var normalizedTargets = string.IsNullOrWhiteSpace(targets) ? "content" : targets.Trim().ToLowerInvariant();

        var mw = new MutedWord { 
            UserId = userId, 
            Word = normalizedWord, 
            MuteBehavior = normalizedBehavior, 
            Targets = normalizedTargets, 
            ExpiresAt = expiresAt,
            ExcludeFollowing = excludeFollowing,
            CreatedAt = DateTime.UtcNow 
        };
        await _unitOfWork.MutedWords.AddAsync(mw);
        await _unitOfWork.CompleteAsync();
        return mw;
    }
    
    public async Task<bool> DeleteMutedWordAsync(Guid userId, int mutedWordId) {
        var mw = await _unitOfWork.MutedWords.Query().FirstOrDefaultAsync(m => m.Id == mutedWordId && m.UserId == userId);
        if (mw == null) return false;
        _unitOfWork.MutedWords.Remove(mw);
        await _unitOfWork.CompleteAsync();
        return true;
    }
    
    public async Task<bool> UpdateHandleAsync(Guid userId, string newHandle) {
        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        if (user == null) return false;
        user.Handle = newHandle;
        _unitOfWork.Users.Update(user);
        await _unitOfWork.CompleteAsync();
        return true;
    }
    
    public async Task<List<User>> GetSuggestedUsersAsync(int limit = 15, Guid? viewerId = null)
    {
        _logger.LogInformation("[GetSuggestions] Fetching suggestions. Limit: {Limit}, Viewer: {Viewer}", limit, viewerId);
        
        // 1. Get local users who have an avatar and a display name (higher quality suggestions)
        var localQualityUsers = await _unitOfWork.Users.Query()
            .Where(u => u.IsBanned == false && !string.IsNullOrEmpty(u.DisplayName))
            .OrderByDescending(u => u.FollowersCount)
            .Take(limit)
            .ToListAsync();

        _logger.LogInformation("[GetSuggestions] Found {Count} local quality users.", localQualityUsers.Count);

        // 2. If we have enough quality local users, return them immediately to avoid network latency.
        // We can fire-and-forget a remote fetch to warm the cache for variety later, but don't block.
        if (localQualityUsers.Count >= limit) 
        {
             _logger.LogInformation("[GetSuggestions] Found sufficient local quality users ({Count}). Returning immediately.", localQualityUsers.Count);
             
             // Background "warm up" of remote suggestions if needed
             _ = Task.Run(async () => {
                 try {
                     using var scope = _scopeFactory.CreateScope();
                     var userService = scope.ServiceProvider.GetRequiredService<IUserService>();
                     await userService.GetSuggestedUsersAsync(limit, viewerId); // This will populate cache/stubs
                 } catch { }
             });

             return localQualityUsers.Take(limit).ToList();
        }

        // 3. Not enough local quality users, fetch remote suggestions
        var remoteSuggestions = await GetRemoteSuggestionsAsync(limit, viewerId);

        // 4. Merge lists, avoid duplicates by DID
        var combined = localQualityUsers.ToList();
        var seenDids = localQualityUsers.Select(u => u.Did).Where(d => !string.IsNullOrEmpty(d)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var remoteUser in remoteSuggestions)
        {
            if (!string.IsNullOrEmpty(remoteUser.Did) && !seenDids.Contains(remoteUser.Did))
            {
                combined.Add(remoteUser);
                seenDids.Add(remoteUser.Did);
            }
            if (combined.Count >= limit) break;
        }

        // 5. If STILL not enough, take ANY local users as last resort
        if (combined.Count < limit)
        {
            var remaining = limit - combined.Count;
            _logger.LogInformation("[GetSuggestions] Still need {Remaining} users. Taking any local users.", remaining);
            
            var anyLocal = await _unitOfWork.Users.Query()
                .Where(u => !seenDids.Contains(u.Did) && u.IsBanned != true)
                .OrderByDescending(u => u.CreatedAt)
                .Take(remaining)
                .ToListAsync();
            combined.AddRange(anyLocal);
        }

        // 6. Last resort: if STILL empty, take some of the highest-follower users regardless of avatar
        if (combined.Count == 0)
        {
            _logger.LogWarning("[GetSuggestions] Combined list is empty! Taking any users as emergency fallback.");
            combined = await _unitOfWork.Users.Query()
                .Where(u => u.IsBanned == false)
                .OrderByDescending(u => u.CreatedAt)
                .Take(limit)
                .ToListAsync();
        }

        // ABSOLUTE FINAL FALLBACK: If combined is STILL empty, literally take the first few users
        if (combined.Count == 0)
        {
            _logger.LogCritical("[GetSuggestions] ABSOLUTE EMERGENCY: No users found even with relaxed filters!");
            combined = await _unitOfWork.Users.Query().Take(limit).ToListAsync();
        }

        return combined.Take(limit).ToList();
    }

    public async Task SyncMutedWordsWithAtProtoAsync(Guid userId) { }


    public async Task<FollowUserResultDto> FollowUserAsync(Guid followerId, Guid followingId)
    {
        var followerUser = await _unitOfWork.Users.GetByIdAsync(followerId);
        var targetUser = await _unitOfWork.Users.GetByIdAsync(followingId);
        if (followerUser == null || targetUser == null) 
        {
            _logger.LogWarning("[FollowUserAsync] User not found. FollowerId: {FollowerId} (Found: {FollowerFound}), FollowingId: {FollowingId} (Found: {FollowingFound})", 
                followerId, followerUser != null, followingId, targetUser != null);
            return new FollowUserResultDto(false, ErrorMessage: "User not found.");
        }

        var existing = await _unitOfWork.Follows.GetAsync(followerId, followingId);
        if (existing != null)
        {
            if (string.IsNullOrWhiteSpace(existing.Tid))
            {
                existing.Tid = existing.Uri?.Split('/').Last() ?? GenerateTid();
                _unitOfWork.Follows.Update(existing);
                await _unitOfWork.CompleteAsync();
            }

            if (string.IsNullOrWhiteSpace(existing.Uri) && !string.IsNullOrWhiteSpace(followerUser.Did))
            {
                existing.Uri = $"at://{followerUser.Did}/app.bsky.graph.follow/{existing.Tid}";
                _unitOfWork.Follows.Update(existing);
                await _unitOfWork.CompleteAsync();
            }

            return new FollowUserResultDto(true, Uri: existing.Uri);
        }

        var follow = new UserFollow
        {
            FollowerId = followerId,
            FollowingId = followingId,
            CreatedAt = DateTime.UtcNow,
            Tid = GenerateTid()
        };

        var shouldSyncToAtProto =
            !string.IsNullOrWhiteSpace(followerUser.Did) &&
            !followerUser.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(targetUser.Did) &&
            !targetUser.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase);

        if (shouldSyncToAtProto)
        {
            try
            {
                var token = await GetOrRefreshBlueskyTokenAsync(followerId);
                if (string.IsNullOrWhiteSpace(token))
                {
                    _logger.LogWarning("[FollowUserAsync] Missing Bluesky token for follower {FollowerId}", followerId);
                    return new FollowUserResultDto(false, ErrorMessage: "Bluesky session expired. Please log out and back in.");
                }

                var requestBody = new Dictionary<string, object?>
                {
                    ["repo"] = followerUser.Did,
                    ["collection"] = "app.bsky.graph.follow",
                    ["record"] = new Dictionary<string, object?>
                    {
                        ["$type"] = "app.bsky.graph.follow",
                        ["subject"] = targetUser.Did,
                        ["createdAt"] = follow.CreatedAt?.ToString("O") ?? DateTime.UtcNow.ToString("O")
                    }
                };

                var result = await _xrpcProxy.ProxyRequestAsync(
                    followerUser.Did,
                    "com.atproto.repo.createRecord",
                    new Dictionary<string, string?>(),
                    token,
                    "POST",
                    requestBody,
                    followerId
                );

                if (!result.Success)
                {
                    _logger.LogWarning(
                        "[FollowUserAsync] Bluesky follow createRecord failed for follower {FollowerDid} -> target {TargetDid}. Status: {Status}, Body: {Body}",
                        followerUser.Did,
                        targetUser.Did,
                        result.StatusCode,
                        result.Content
                    );

                    // Aggressive sync: if any error occurs that might be a conflict or block, try to sync state
                    if (result.StatusCode == 400 || result.StatusCode == 409 || result.StatusCode == 403)
                    {
                        _logger.LogInformation("[FollowUserAsync] Attempting state sync after remote failure {Status} for {TargetDid}", result.StatusCode, targetUser.Did);
                        
                        // Resolve the profile from remote without cache to get latest viewer state
                        var (refreshedUser, _) = await ResolveRemoteProfileInternalAsync(targetUser.Did, token, followerId);
                        if (refreshedUser != null)
                        {
                            var syncedFollow = await _unitOfWork.Follows.GetAsync(followerId, followingId);
                            if (syncedFollow != null && !string.IsNullOrWhiteSpace(syncedFollow.Uri))
                            {
                                return new FollowUserResultDto(true, Uri: syncedFollow.Uri);
                            }
                        }
                    }

                    string errorMsg = "Could not follow user on Bluesky.";
                    if (result.Content?.Contains("blocked") == true) errorMsg = "You are blocked by this user.";
                    return new FollowUserResultDto(false, ErrorMessage: $"{errorMsg} (Status: {result.StatusCode})");
                }

                using var doc = JsonDocument.Parse(result.Content);
                follow.Uri = doc.RootElement.TryGetProperty("uri", out var uriProp) ? uriProp.GetString() : null;
                follow.Cid = doc.RootElement.TryGetProperty("cid", out var cidProp) ? cidProp.GetString() : null;
                follow.Tid = follow.Uri?.Split('/').Last() ?? follow.Tid;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[FollowUserAsync] Error creating Bluesky follow for follower {FollowerId} and target {TargetId}", followerId, followingId);
                return new FollowUserResultDto(false, ErrorMessage: "An internal error occurred while following.");
            }
        }
        else if (!string.IsNullOrWhiteSpace(followerUser.Did))
        {
            follow.Uri = $"at://{followerUser.Did}/app.bsky.graph.follow/{follow.Tid}";
        }

        await _unitOfWork.Follows.AddOrUpdateAsync(follow);
        
        // Update counts
        followerUser.FollowingCount = (followerUser.FollowingCount ?? 0) + 1;
        targetUser.FollowersCount = (targetUser.FollowersCount ?? 0) + 1;

        await _unitOfWork.CompleteAsync();
        
        // [FIX] Invalidate profile cache and trigger mutation guard
        await InvalidateProfileCacheAsync(followerId, targetUser.Did, targetUser.Handle);
        
        var finalUri = follow.Uri ?? (!string.IsNullOrWhiteSpace(followerUser.Did) ? $"at://{followerUser.Did}/app.bsky.graph.follow/{follow.Tid}" : null);
        return new FollowUserResultDto(true, Uri: finalUri);
    }

    public async Task<bool> UnfollowUserAsync(Guid followerId, Guid followingId)
    {
        var follow = await _unitOfWork.Follows.GetAsync(followerId, followingId);
        if (follow == null) return true;

        var followerUser = await _unitOfWork.Users.GetByIdAsync(followerId);
        var targetUser = await _unitOfWork.Users.GetByIdAsync(followingId);
        var shouldSyncToAtProto =
            followerUser != null &&
            !string.IsNullOrWhiteSpace(followerUser.Did) &&
            !followerUser.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase) &&
            targetUser != null &&
            !string.IsNullOrWhiteSpace(targetUser.Did) &&
            !targetUser.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase);

        if (shouldSyncToAtProto)
        {
            try
            {
                var token = await GetOrRefreshBlueskyTokenAsync(followerId);
                if (string.IsNullOrWhiteSpace(token))
                {
                    _logger.LogWarning("[UnfollowUserAsync] Missing Bluesky token for follower {FollowerId}", followerId);
                    return false;
                }

                var followTid = follow.Tid;
                if (string.IsNullOrWhiteSpace(followTid) && !string.IsNullOrWhiteSpace(follow.Uri))
                {
                    followTid = follow.Uri.Split('/').Last();
                }

                if (string.IsNullOrWhiteSpace(followTid))
                {
                    _logger.LogWarning("[UnfollowUserAsync] Missing follow record key for follower {FollowerId} and target {TargetId}", followerId, followingId);
                    return false;
                }

                var result = await _xrpcProxy.ProxyRequestAsync(
                    followerUser!.Did,
                    "com.atproto.repo.deleteRecord",
                    new Dictionary<string, string?>(),
                    token,
                    "POST",
                    new Dictionary<string, object?>
                    {
                        ["repo"] = followerUser.Did,
                        ["collection"] = "app.bsky.graph.follow",
                        ["rkey"] = followTid
                    },
                    followerId
                );

                if (!result.Success)
                {
                    _logger.LogWarning(
                        "[UnfollowUserAsync] Bluesky follow deleteRecord failed for follower {FollowerDid} -> target {TargetDid}. Status: {Status}, Body: {Body}",
                        followerUser.Did,
                        targetUser!.Did,
                        result.StatusCode,
                        result.Content
                    );
                    return false;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[UnfollowUserAsync] Error deleting Bluesky follow for follower {FollowerId} and target {TargetId}", followerId, followingId);
                return false;
            }
        }

        _unitOfWork.Follows.Remove(follow);
        
        if (followerUser != null) followerUser.FollowingCount = Math.Max(0, (followerUser.FollowingCount ?? 0) - 1);
        if (targetUser != null) targetUser.FollowersCount = Math.Max(0, (targetUser.FollowersCount ?? 0) - 1);

        await _unitOfWork.CompleteAsync();
        
        // [FIX] Invalidate profile cache and trigger mutation guard
        if (targetUser != null)
        {
            await InvalidateProfileCacheAsync(followerId, targetUser.Did, targetUser.Handle);
        }
        
        return true;
    }

    public async Task<bool> BlockUserAsync(Guid userId, Guid targetUserId)
    {
        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        var target = await _unitOfWork.Users.GetByIdAsync(targetUserId);

        if (user == null || target == null) return false;

        var existing = await _unitOfWork.Blocks.Query()
            .FirstOrDefaultAsync(b => b.UserId == userId && b.BlockedUserId == targetUserId);
        
        if (existing != null) return true;

        var block = new BlockedAccount 
        { 
            UserId = userId, 
            BlockedUserId = targetUserId, 
            CreatedAt = DateTime.UtcNow,
            Tid = GenerateTid()
        };

        var shouldSyncToAtProto =
            !string.IsNullOrWhiteSpace(user.Did) &&
            !user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(target.Did) &&
            !target.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase);

        if (shouldSyncToAtProto)
        {
            try
            {
                var token = await GetOrRefreshBlueskyTokenAsync(userId);
                if (!string.IsNullOrWhiteSpace(token))
                {
                    var requestBody = new Dictionary<string, object?>
                    {
                        ["repo"] = user.Did,
                        ["collection"] = "app.bsky.graph.block",
                        ["record"] = new Dictionary<string, object?>
                        {
                            ["$type"] = "app.bsky.graph.block",
                            ["subject"] = target.Did,
                            ["createdAt"] = block.CreatedAt?.ToString("O") ?? DateTime.UtcNow.ToString("O")
                        }
                    };

                    var result = await _xrpcProxy.ProxyRequestAsync(
                        user.Did,
                        "com.atproto.repo.createRecord",
                        new Dictionary<string, string?>(),
                        token,
                        "POST",
                        requestBody,
                        userId
                    );

                    if (result.Success)
                    {
                        using var doc = JsonDocument.Parse(result.Content);
                        block.Uri = doc.RootElement.TryGetProperty("uri", out var uriProp) ? uriProp.GetString() : null;
                        block.Cid = doc.RootElement.TryGetProperty("cid", out var cidProp) ? cidProp.GetString() : null;
                        block.Tid = block.Uri?.Split('/').Last() ?? block.Tid;
                    }
                    else
                    {
                        _logger.LogWarning("[BlockUserAsync] ATProto block failed: {Status}, {Body}", result.StatusCode, result.Content);
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[BlockUserAsync] Error syncing block for user {UserId} -> {TargetId}", userId, targetUserId);
                return false;
            }
        }
        else if (!string.IsNullOrWhiteSpace(user.Did))
        {
            block.Uri = $"at://{user.Did}/app.bsky.graph.block/{block.Tid}";
        }

        await _unitOfWork.Blocks.AddAsync(block);
        await _unitOfWork.CompleteAsync();
        
        // [FIX] Invalidate profile cache and trigger mutation guard
        await InvalidateProfileCacheAsync(userId, target.Did, target.Handle);
        
        return true;
    }

    public async Task<bool> UnblockUserAsync(Guid userId, Guid targetUserId)
    {
        var block = await _unitOfWork.Blocks.Query()
            .FirstOrDefaultAsync(b => b.UserId == userId && b.BlockedUserId == targetUserId);
        
        if (block == null) return true;

        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        var target = await _unitOfWork.Users.GetByIdAsync(targetUserId);

        var shouldSyncToAtProto =
            user != null && !string.IsNullOrWhiteSpace(user.Did) &&
            !user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase) &&
            target != null && !string.IsNullOrWhiteSpace(target.Did) &&
            !target.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase);

        if (shouldSyncToAtProto)
        {
            try
            {
                var token = await GetOrRefreshBlueskyTokenAsync(userId);
                var rkey = block.Tid ?? block.Uri?.Split('/').Last();

                if (!string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(rkey))
                {
                    var result = await _xrpcProxy.ProxyRequestAsync(
                        user!.Did,
                        "com.atproto.repo.deleteRecord",
                        new Dictionary<string, string?>(),
                        token,
                        "POST",
                        new Dictionary<string, object?>
                        {
                            ["repo"] = user.Did,
                            ["collection"] = "app.bsky.graph.block",
                            ["rkey"] = rkey
                        },
                        userId
                    );

                    if (!result.Success)
                    {
                        _logger.LogWarning("[UnblockUserAsync] ATProto unblock failed: {Status}, {Body}", result.StatusCode, result.Content);
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[UnblockUserAsync] Error syncing unblock for user {UserId} -> {TargetId}", userId, targetUserId);
                return false;
            }
        }

        _unitOfWork.Blocks.Remove(block);
        await _unitOfWork.CompleteAsync();
        
        // [FIX] Invalidate profile cache and trigger mutation guard
        if (target != null)
        {
            await InvalidateProfileCacheAsync(userId, target.Did, target.Handle);
        }
        
        return true;
    }


    public async Task<bool> MuteUserAsync(Guid userId, Guid targetUserId)
    {
        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        var target = await _unitOfWork.Users.GetByIdAsync(targetUserId);

        if (user == null || target == null) return false;

        var existing = await _unitOfWork.Mutes.IsMutedAsync(userId, targetUserId);
        if (existing) return true;

        var shouldSyncToAtProto =
            !string.IsNullOrWhiteSpace(user.Did) &&
            !user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(target.Did) &&
            !target.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase);

        if (shouldSyncToAtProto)
        {
            try
            {
                var token = await GetOrRefreshBlueskyTokenAsync(userId);
                if (!string.IsNullOrWhiteSpace(token))
                {
                    var result = await _xrpcProxy.ProxyRequestAsync(
                        user.Did,
                        "app.bsky.graph.muteActor",
                        new Dictionary<string, string?>(),
                        token,
                        "POST",
                        new Dictionary<string, object?> { ["actor"] = target.Did }
                    );

                    if (!result.Success)
                    {
                        _logger.LogWarning("[MuteUserAsync] ATProto mute failed: {Status}, {Body}", result.StatusCode, result.Content);
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[MuteUserAsync] Error syncing mute for user {UserId} -> {TargetId}", userId, targetUserId);
                return false;
            }
        }

        var mute = new MutedAccount { UserId = userId, MutedUserId = targetUserId, CreatedAt = DateTime.UtcNow };
        await _unitOfWork.Mutes.AddAsync(mute);
        await _unitOfWork.CompleteAsync();
        
        // [FIX] Invalidate profile cache and trigger mutation guard
        await InvalidateProfileCacheAsync(userId, target.Did, target.Handle);
        
        return true;
    }

    public async Task<bool> UnmuteUserAsync(Guid userId, Guid targetUserId)
    {
        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        var target = await _unitOfWork.Users.GetByIdAsync(targetUserId);

        if (user == null || target == null) return false;

        var mute = await _unitOfWork.Mutes.Query().FirstOrDefaultAsync(m => m.UserId == userId && m.MutedUserId == targetUserId);
        if (mute == null) return true;

        var shouldSyncToAtProto =
            !string.IsNullOrWhiteSpace(user.Did) &&
            !user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(target.Did) &&
            !target.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase);

        if (shouldSyncToAtProto)
        {
            try
            {
                var token = await GetOrRefreshBlueskyTokenAsync(userId);
                if (!string.IsNullOrWhiteSpace(token))
                {
                    var result = await _xrpcProxy.ProxyRequestAsync(
                        user.Did,
                        "app.bsky.graph.unmuteActor",
                        new Dictionary<string, string?>(),
                        token,
                        "POST",
                        new Dictionary<string, object?> { ["actor"] = target.Did }
                    );

                    if (!result.Success)
                    {
                        _logger.LogWarning("[UnmuteUserAsync] ATProto unmute failed: {Status}, {Body}", result.StatusCode, result.Content);
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[UnmuteUserAsync] Error syncing unmute for user {UserId} -> {TargetId}", userId, targetUserId);
                return false;
            }
        }

        _unitOfWork.Mutes.Remove(mute);
        await _unitOfWork.CompleteAsync();
        
        // [FIX] Invalidate profile cache and trigger mutation guard
        await InvalidateProfileCacheAsync(userId, target.Did, target.Handle);
        
        return true;
    }

    public async Task<bool> HideRepostsAsync(Guid userId, Guid targetUserId)
    {
        var existing = await _unitOfWork.HiddenRepostAccounts.Query()
            .AnyAsync(h => h.UserId == userId && h.TargetUserId == targetUserId);
        if (existing) return true;

        var item = new HiddenRepostAccount
        {
            UserId = userId,
            TargetUserId = targetUserId,
            CreatedAt = DateTime.UtcNow
        };
        await _unitOfWork.HiddenRepostAccounts.AddAsync(item);
        await _unitOfWork.CompleteAsync();
        return true;
    }

    public async Task<bool> ShowRepostsAsync(Guid userId, Guid targetUserId)
    {
        var item = await _unitOfWork.HiddenRepostAccounts.Query()
            .FirstOrDefaultAsync(h => h.UserId == userId && h.TargetUserId == targetUserId);
        if (item == null) return true;

        _unitOfWork.HiddenRepostAccounts.Remove(item);
        await _unitOfWork.CompleteAsync();
        return true;
    }

    public async Task<bool> IsRepostsHiddenAsync(Guid userId, Guid targetUserId)
    {
        return await _unitOfWork.HiddenRepostAccounts.Query()
            .AnyAsync(h => h.UserId == userId && h.TargetUserId == targetUserId);
    }

    public async Task<List<Guid>> GetHiddenRepostUserIdsAsync(Guid userId)
    {
        return await _unitOfWork.HiddenRepostAccounts.Query()
            .Where(h => h.UserId == userId)
            .Select(h => h.TargetUserId)
            .ToListAsync();
    }


    public async Task<(List<User> Users, string? Cursor)> GetMutedUsersAsync(Guid userId, int limit = 50, string? cursor = null)
    {
        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        if (user != null && !string.IsNullOrWhiteSpace(user.Did) && !user.Did.StartsWith("did:local:"))
        {
            try
            {
                var token = await GetOrRefreshBlueskyTokenAsync(userId);
                if (!string.IsNullOrWhiteSpace(token))
                {
                    var url = $"https://api.bsky.app/xrpc/app.bsky.graph.getMutes?limit={limit}";
                    if (!string.IsNullOrEmpty(cursor)) url += $"&cursor={cursor}";

                    using var client = _httpClientFactory.CreateClient();
                    client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone-Backend");
                    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    var response = await client.GetAsync(url, cts.Token);
                    if (response.IsSuccessStatusCode)
                    {
                        var content = await response.Content.ReadAsStringAsync();
                        using var doc = JsonDocument.Parse(content);
                        var mutes = doc.RootElement.GetProperty("mutes");
                        var nextCursor = doc.RootElement.TryGetProperty("cursor", out var cp) ? cp.GetString() : null;

                        var users = new List<User>();
                        var stubCache = new Dictionary<string, User>(StringComparer.OrdinalIgnoreCase);
                        foreach (var actor in mutes.EnumerateArray())
                        {
                            var u = await ResolveStubRemoteProfileAsync(actor, stubCache, viewerId: userId);
                            if (u != null)
                            {
                                var isMutedLocally = await _unitOfWork.Mutes.Query()
                                    .AnyAsync(m => m.UserId == userId && m.MutedUserId == u.Id);
                                if (isMutedLocally)
                                {
                                    users.Add(u);
                                }
                            }
                        }
                        await _unitOfWork.CompleteAsync();
                        return (users, nextCursor);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[GetMutedUsersAsync] Error fetching remote mutes for user {UserId}", userId);
            }
        }

        var localMutes = await _unitOfWork.Mutes.Query()
            .Include(m => m.MutedUser)
            .Where(m => m.UserId == userId)
            .Take(limit)
            .ToListAsync();
        return (localMutes.Select(m => m.MutedUser).ToList(), null);
    }

    public async Task<(List<User> Users, string? Cursor)> GetBlockedUsersAsync(Guid userId, int limit = 50, string? cursor = null)
    {
        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        if (user != null && !string.IsNullOrWhiteSpace(user.Did) && !user.Did.StartsWith("did:local:"))
        {
            try
            {
                var token = await GetOrRefreshBlueskyTokenAsync(userId);
                if (!string.IsNullOrWhiteSpace(token))
                {
                    var url = $"https://api.bsky.app/xrpc/app.bsky.graph.getBlocks?limit={limit}";
                    if (!string.IsNullOrEmpty(cursor)) url += $"&cursor={cursor}";

                    using var client = _httpClientFactory.CreateClient();
                    client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone-Backend");
                    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    var response = await client.GetAsync(url, cts.Token);
                    if (response.IsSuccessStatusCode)
                    {
                        var content = await response.Content.ReadAsStringAsync();
                        using var doc = JsonDocument.Parse(content);
                        var blocks = doc.RootElement.GetProperty("blocks");
                        var nextCursor = doc.RootElement.TryGetProperty("cursor", out var cp) ? cp.GetString() : null;

                        var users = new List<User>();
                        var stubCache = new Dictionary<string, User>(StringComparer.OrdinalIgnoreCase);
                        foreach (var actor in blocks.EnumerateArray())
                        {
                            var u = await ResolveStubRemoteProfileAsync(actor, stubCache, viewerId: userId);
                            if (u != null)
                            {
                                var isBlockedLocally = await _unitOfWork.Blocks.Query()
                                    .AnyAsync(b => b.UserId == userId && b.BlockedUserId == u.Id);
                                if (isBlockedLocally)
                                {
                                    users.Add(u);
                                }
                            }
                        }
                        await _unitOfWork.CompleteAsync();
                        return (users, nextCursor);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[GetBlockedUsersAsync] Error fetching remote blocks for user {UserId}", userId);
            }
        }

        var localBlocks = await _unitOfWork.Blocks.Query()
            .Include(b => b.BlockedUser)
            .Where(b => b.UserId == userId)
            .Take(limit)
            .ToListAsync();
        return (localBlocks.Select(b => b.BlockedUser).ToList(), null);
    }


    public async Task<Dictionary<Guid, UserRelationshipStatusDto>> GetInteractionStatusesAsync(Guid viewerId, IEnumerable<Guid> targetIds, bool refreshRemote = true)
    {
        var targetIdList = targetIds.Distinct().ToList();
        if (!targetIdList.Any()) return new Dictionary<Guid, UserRelationshipStatusDto>();

        var targetUsers = await _unitOfWork.Users.Query()
            .Where(u => targetIdList.Contains(u.Id))
            .Select(u => new User
            {
                Id = u.Id,
                Did = u.Did,
                Handle = u.Handle
            })
            .ToListAsync();

        var remoteStatusMap = refreshRemote
            ? await FetchRemoteInteractionStatusesAsync(viewerId, targetUsers)
            : new Dictionary<Guid, UserRelationshipStatusDto>();

        // 1. Fetch Follows (viewer follows target)
        var follows = await _unitOfWork.Follows.Query()
            .Where(f => f.FollowerId == viewerId && targetIdList.Contains(f.FollowingId))
            .ToListAsync();

        var followsMap = follows
        .GroupBy(f => f.FollowingId)
        .ToDictionary(g => g.Key, g => g.First());

        // 2. Fetch Blocks (viewer blocks target)
        var blocking = await _unitOfWork.Blocks.Query()
            .Where(b => b.UserId == viewerId && targetIdList.Contains(b.BlockedUserId))
            .ToListAsync();
            
        var blockingMap = blocking
        .GroupBy(b => b.BlockedUserId)
        .ToDictionary(g => g.Key, g => g.First());

        // 3. Fetch BlockedBy (target blocks viewer)
        var blockedBy = await _unitOfWork.Blocks.Query()
            .Where(b => b.BlockedUserId == viewerId && targetIdList.Contains(b.UserId))
            .Select(b => b.UserId)
            .ToListAsync();

        // 4. Fetch FollowedBy (target follows viewer)
        var followedBy = await _unitOfWork.Follows.Query()
            .Where(f => f.FollowingId == viewerId && targetIdList.Contains(f.FollowerId))
            .Select(f => f.FollowerId)
            .ToListAsync();

        // 5. Fetch Mutes (viewer mutes target)
        var mutes = await _unitOfWork.Mutes.Query()
            .Where(m => m.UserId == viewerId && targetIdList.Contains(m.MutedUserId))
            .Select(m => m.MutedUserId)
            .ToListAsync();

        var result = new Dictionary<Guid, UserRelationshipStatusDto>();
        var usersById = targetUsers.ToDictionary(u => u.Id);

        foreach (var id in targetIdList)
        {
            var dbStatus = new UserRelationshipStatusDto(
                IsFollowing: followsMap.ContainsKey(id),
                IsFollowedBy: followedBy.Contains(id),
                IsBlocking: blockingMap.ContainsKey(id),
                IsBlockedBy: blockedBy.Contains(id),
                IsMuted: mutes.Contains(id),
                FollowingReference: followsMap.TryGetValue(id, out var f) ? f.Uri : null,
                BlockingReference: blockingMap.TryGetValue(id, out var b) ? b.Uri : null
            );

            if (remoteStatusMap.TryGetValue(id, out var remoteStatus))
            {
                // [FIX] Relationship Synchronization Guard:
                // Check if a mutation was recently performed for this specific user.
                bool isRecentMutation = false;
                if (usersById.TryGetValue(id, out var user) && !string.IsNullOrEmpty(user.Did))
                {
                    isRecentMutation = _recentMutations.TryGetValue($"{viewerId}:{user.Did.ToLowerInvariant()}", out var lastM) && (DateTime.UtcNow - lastM < TimeSpan.FromSeconds(60));
                }

                if (isRecentMutation)
                {
                    _logger.LogInformation("[RelationshipGuard] Batch: Applying authoritative Local Truth for {TargetId} due to recent mutation.", id);
                    result[id] = dbStatus;
                }
                else
                {
                    // Blend: Local DB wins for presence, Remote wins for federation info
                    result[id] = remoteStatus with
                    {
                        IsFollowing = dbStatus.IsFollowing || remoteStatus.IsFollowing,
                        IsBlocking = dbStatus.IsBlocking || remoteStatus.IsBlocking,
                        IsMuted = dbStatus.IsMuted || remoteStatus.IsMuted,
                        FollowingReference = dbStatus.FollowingReference ?? remoteStatus.FollowingReference,
                        BlockingReference = dbStatus.BlockingReference ?? remoteStatus.BlockingReference
                    };
                }
            }
            else
            {
                result[id] = dbStatus;
            }
        }

        return result;
    }

    public async Task<Dictionary<string, UserRelationshipStatusDto>> GetInteractionStatusesByDidsAsync(Guid viewerId, IEnumerable<string> dids)
    {
        var didList = dids
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var result = new Dictionary<string, UserRelationshipStatusDto>(StringComparer.OrdinalIgnoreCase);
        if (!didList.Any()) return result;

        // Try to enrich from AppView if viewer has a token
        var token = await GetOrRefreshBlueskyTokenAsync(viewerId);
        if (!string.IsNullOrWhiteSpace(token))
        {
            using var client = _httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone-Backend");
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            foreach (var batch in didList.Chunk(25))
            {
                var url = "https://api.bsky.app/xrpc/app.bsky.actor.getProfiles?" +
                          string.Join("&", batch.Select(d => $"actors={Uri.EscapeDataString(d)}"));
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    var response = await client.GetAsync(url, cts.Token);
                    if (!response.IsSuccessStatusCode) continue;
                    var content = await response.Content.ReadAsStringAsync();
                    using var doc = System.Text.Json.JsonDocument.Parse(content);
                    if (!doc.RootElement.TryGetProperty("profiles", out var profilesProp)) continue;
                    foreach (var profile in profilesProp.EnumerateArray())
                    {
                        if (!profile.TryGetProperty("did", out var didProp)) continue;
                        var did = didProp.GetString();
                        if (string.IsNullOrEmpty(did)) continue;
                        var status = profile.TryGetProperty("viewer", out var viewerProp)
                            ? BuildInteractionStatusFromViewer(viewerProp)
                            : new UserRelationshipStatusDto(false, false, false, false, false, null, null);
                        result[did] = status;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[GetInteractionStatusesByDidsAsync] Batch fetch failed for viewer {ViewerId}", viewerId);
                }
            }
        }

        // For DIDs not returned by AppView, fall back to local DB
        var missing = didList.Where(d => !result.ContainsKey(d)).ToList();
        if (missing.Any())
        {
            var localUsers = await _unitOfWork.Users.Query()
                .Where(u => missing.Contains(u.Did!))
                .Select(u => new { u.Id, u.Did })
                .ToListAsync();

            if (localUsers.Any())
            {
                var localIds = localUsers.Select(u => u.Id).ToList();
                var localStatuses = await GetInteractionStatusesAsync(viewerId, localIds, refreshRemote: false);
                foreach (var lu in localUsers)
                {
                    if (!string.IsNullOrEmpty(lu.Did) && localStatuses.TryGetValue(lu.Id, out var s))
                        result[lu.Did] = s;
                }
            }
        }

        return result;
    }

    private async Task<Dictionary<Guid, UserRelationshipStatusDto>> FetchRemoteInteractionStatusesAsync(Guid viewerId, IEnumerable<User> targetUsers)
    {
        var remoteTargets = targetUsers
            .Where(u =>
                u.Id != viewerId &&
                !string.IsNullOrWhiteSpace(u.Did) &&
                !(u.Handle?.EndsWith($".{_config["DomainName"]}", StringComparison.OrdinalIgnoreCase) ?? false))
            .GroupBy(u => u.Did!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        if (!remoteTargets.Any())
        {
            return new Dictionary<Guid, UserRelationshipStatusDto>();
        }

        var token = await GetOrRefreshBlueskyTokenAsync(viewerId);
        if (string.IsNullOrWhiteSpace(token))
        {
            return new Dictionary<Guid, UserRelationshipStatusDto>();
        }

        using var client = _httpClientFactory.CreateClient();
        client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone-Backend");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var result = new Dictionary<Guid, UserRelationshipStatusDto>();

        foreach (var batch in remoteTargets.Keys.Chunk(25))
        {
            var url = "https://api.bsky.app/xrpc/app.bsky.actor.getProfiles?" + string.Join("&", batch.Select(d => $"actors={Uri.EscapeDataString(d)}"));
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var response = await client.GetAsync(url, cts.Token);
                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }

                var content = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(content);
                if (!doc.RootElement.TryGetProperty("profiles", out var profilesProp))
                {
                    continue;
                }

                foreach (var profile in profilesProp.EnumerateArray())
                {
                    if (!profile.TryGetProperty("did", out var didProp))
                    {
                        continue;
                    }

                    var did = didProp.GetString();
                    if (string.IsNullOrWhiteSpace(did) || !remoteTargets.TryGetValue(did, out var targetUser))
                    {
                        continue;
                    }

                    if (!profile.TryGetProperty("viewer", out var viewerProp))
                    {
                        continue;
                    }

                    var remoteStatus = BuildInteractionStatusFromViewer(viewerProp);
                    result[targetUser.Id] = remoteStatus;
                    await SyncRelationshipStatusWithAtProtoAsync(viewerId, targetUser, viewerProp);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[FetchRemoteInteractionStatusesAsync] Failed to refresh remote viewer statuses for viewer {ViewerId}", viewerId);
            }
        }

        if (result.Count > 0)
        {
            await _unitOfWork.CompleteAsync();
        }

        return result;
    }

    private static UserRelationshipStatusDto BuildInteractionStatusFromViewer(JsonElement viewerProp)
    {
        string? followingReference = null;
        string? blockingReference = null;
        var isFollowing = false;
        var isFollowedBy = false;
        var isBlocking = false;
        var isBlockedBy = false;
        var isMuted = false;

        if (viewerProp.ValueKind == JsonValueKind.Object)
        {
            if (viewerProp.TryGetProperty("following", out var followingProp) && followingProp.ValueKind == JsonValueKind.String)
            {
                followingReference = followingProp.GetString();
                isFollowing = !string.IsNullOrWhiteSpace(followingReference);
            }

            if (viewerProp.TryGetProperty("blocking", out var blockingProp) && blockingProp.ValueKind == JsonValueKind.String)
            {
                blockingReference = blockingProp.GetString();
                isBlocking = !string.IsNullOrWhiteSpace(blockingReference);
            }

            if (viewerProp.TryGetProperty("followedBy", out var followedByProp))
            {
                if (followedByProp.ValueKind == JsonValueKind.True)
                {
                    isFollowedBy = true;
                }
                else if (followedByProp.ValueKind == JsonValueKind.String)
                {
                    isFollowedBy = !string.IsNullOrWhiteSpace(followedByProp.GetString());
                }
            }

            if (viewerProp.TryGetProperty("blockedBy", out var blockedByProp) && blockedByProp.ValueKind == JsonValueKind.True)
            {
                isBlockedBy = true;
            }

            if (viewerProp.TryGetProperty("muted", out var mutedProp) && mutedProp.ValueKind == JsonValueKind.True)
            {
                isMuted = true;
            }
        }

        return new UserRelationshipStatusDto(
            IsFollowing: isFollowing,
            IsFollowedBy: isFollowedBy,
            IsBlocking: isBlocking,
            IsBlockedBy: isBlockedBy,
            IsMuted: isMuted,
            FollowingReference: followingReference,
            BlockingReference: blockingReference
        );
    }

    public async Task SyncInteractionsBatchAsync(Guid viewerId, IEnumerable<string> dids)
    {
        if (dids == null) return;

        var normalizedDids = dids
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d => d.ToLowerInvariant())
            .Distinct()
            .ToList();
        if (!normalizedDids.Any()) return;
        
        // Keep this short so external Bluesky follow changes appear quickly after navigation.
        var syncCacheKey = $"viewer_sync_batch:{viewerId}:{string.Join(",", normalizedDids.OrderBy(d => d)).GetHashCode()}";
        if (await _cacheService.GetAsync<bool>(syncCacheKey)) return;

        _logger.LogInformation("[SyncInteractionsBatchAsync] Refreshing statuses for {Count} users for viewer {ViewerId}", normalizedDids.Count, viewerId);

        try
        {
            var token = await GetOrRefreshBlueskyTokenAsync(viewerId);
            if (string.IsNullOrEmpty(token)) return;

            using var client = _httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone-Backend");
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            // getProfiles takes up to 25 actors
            for (int i = 0; i < normalizedDids.Count; i += 25)
            {
                var batch = normalizedDids.Skip(i).Take(25).ToList();
                var url = "https://api.bsky.app/xrpc/app.bsky.actor.getProfiles?" + string.Join("&", batch.Select(d => $"actors={d}"));

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var response = await client.GetAsync(url, cts.Token);
                if (response.IsSuccessStatusCode)
                {
                    var content = await response.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(content);
                    if (doc.RootElement.TryGetProperty("profiles", out var profilesProp))
                    {
                        // Merge before fetching to ensure only primary ones are fetched
                        await MergeDuplicateUsersBatchAsync(batch);

                        var usersFromDb = await _unitOfWork.Users.GetByDidsAsync(batch);
                        var usersMap = usersFromDb
                            .Where(u => !string.IsNullOrEmpty(u.Did))
                            .GroupBy(u => u.Did.ToLowerInvariant())
                            .ToDictionary(g => g.Key, g => g.OrderBy(u => u.CreatedAt).First());

                        foreach (var profile in profilesProp.EnumerateArray())
                        {
                            if (profile.TryGetProperty("did", out var didProp) && 
                                usersMap.TryGetValue(didProp.GetString()?.ToLowerInvariant() ?? "", out var user))
                            {
                                if (profile.TryGetProperty("viewer", out var viewerProp))
                                {
                                    await SyncRelationshipStatusWithAtProtoAsync(viewerId, user, viewerProp);
                                }
                            }
                        }
                    }
                }
            }

            await _unitOfWork.CompleteAsync();
            await _cacheService.SetAsync(syncCacheKey, true, TimeSpan.FromSeconds(30));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[SyncInteractionsBatchAsync] Error during batch sync");
        }
    }

    public async Task SyncRelationshipStatusWithAtProtoAsync(Guid viewerId, User targetUser, JsonElement viewerProp)
    {
        // [FIX] Relationship Synchronization Guard:
        // Do not sync relationship from remote if the user just performed an action in our UI.
        // This prevents stale AppView data from overwriting our fresh local DB intent 
        // while the action is still federating.
        if (!string.IsNullOrEmpty(targetUser.Did) && _recentMutations.TryGetValue($"{viewerId}:{targetUser.Did.ToLowerInvariant()}", out var lastMutation))
        {
            if (DateTime.UtcNow - lastMutation < TimeSpan.FromSeconds(60))
            {
                _logger.LogInformation("[RelationshipGuard] Skipping sync for {TargetDid} (viewer {ViewerId}) due to recent mutation ({Elapsed:N1}s ago)", targetUser.Did, viewerId, (DateTime.UtcNow - lastMutation).TotalSeconds);
                return;
            }
            else
            {
                // Clean up old entries
                _recentMutations.TryRemove($"{viewerId}:{targetUser.Did.ToLowerInvariant()}", out _);
            }
        }

        try
        {
            var tasks = new List<Task>();

            // 1. Sync Follow Status
            if (viewerProp.TryGetProperty("following", out var followingProp) && followingProp.ValueKind == JsonValueKind.String)
            {
                var followingUri = followingProp.GetString();
                if (!string.IsNullOrEmpty(followingUri))
                {
                    tasks.Add(Task.Run(async () =>
                    {
                        using var scope = _scopeFactory.CreateScope();
                        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                        var existingFollow = await uow.Follows.GetAsync(viewerId, targetUser.Id);
                        if (existingFollow == null)
                        {
                            await uow.Follows.AddAsync(new UserFollow
                            {
                                FollowerId = viewerId,
                                FollowingId = targetUser.Id,
                                Uri = followingUri,
                                CreatedAt = DateTime.UtcNow,
                                Tid = followingUri.Split('/').Last()
                            });
                        }
                        else if (existingFollow.Uri != followingUri)
                        {
                            existingFollow.Uri = followingUri;
                            existingFollow.Tid = followingUri.Split('/').Last();
                            uow.Follows.Update(existingFollow);
                        }
                        await uow.CompleteAsync();
                    }));
                }
                else
                {
                    tasks.Add(Task.Run(async () =>
                    {
                        using var scope = _scopeFactory.CreateScope();
                        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                        var existingFollow = await uow.Follows.GetAsync(viewerId, targetUser.Id);
                        if (existingFollow != null && !string.IsNullOrEmpty(existingFollow.Uri) && (existingFollow.Uri.Contains(".bsky.") || existingFollow.Uri.Contains("at://")))
                        {
                            uow.Follows.Remove(existingFollow);
                            await uow.CompleteAsync();
                        }
                    }));
                }
            }

            // 2. Sync Mute Status
            if (viewerProp.TryGetProperty("muted", out var mutedProp))
            {
                if (mutedProp.ValueKind == JsonValueKind.True)
                {
                    tasks.Add(Task.Run(async () =>
                    {
                        using var scope = _scopeFactory.CreateScope();
                        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                        if (!await uow.Mutes.IsMutedAsync(viewerId, targetUser.Id))
                        {
                            await uow.Mutes.AddAsync(new MutedAccount
                            {
                                UserId = viewerId,
                                MutedUserId = targetUser.Id,
                                CreatedAt = DateTime.UtcNow
                            });
                            await uow.CompleteAsync();
                        }
                    }));
                }
                else
                {
                    tasks.Add(Task.Run(async () =>
                    {
                        using var scope = _scopeFactory.CreateScope();
                        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                        var existingMute = await uow.Mutes.Query()
                            .FirstOrDefaultAsync(m => m.UserId == viewerId && m.MutedUserId == targetUser.Id);
                        if (existingMute != null)
                        {
                            uow.Mutes.Remove(existingMute);
                            await uow.CompleteAsync();
                        }
                    }));
                }
            }

            // 3. Sync Block Status
            if (viewerProp.TryGetProperty("blocking", out var blockingProp) && blockingProp.ValueKind == JsonValueKind.String)
            {
                var blockingUri = blockingProp.GetString();
                if (!string.IsNullOrEmpty(blockingUri))
                {
                    tasks.Add(Task.Run(async () =>
                    {
                        using var scope = _scopeFactory.CreateScope();
                        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                        var existingBlock = await uow.Blocks.Query()
                            .FirstOrDefaultAsync(b => b.UserId == viewerId && b.BlockedUserId == targetUser.Id);
                        if (existingBlock == null)
                        {
                            await uow.Blocks.AddAsync(new BlockedAccount
                            {
                                UserId = viewerId,
                                BlockedUserId = targetUser.Id,
                                CreatedAt = DateTime.UtcNow,
                                Uri = blockingUri
                            });
                        }
                        else if (existingBlock.Uri != blockingUri)
                        {
                            existingBlock.Uri = blockingUri;
                            uow.Blocks.Update(existingBlock);
                        }
                        await uow.CompleteAsync();
                    }));
                }
            }
            else
            {
                tasks.Add(Task.Run(async () =>
                {
                    using var scope = _scopeFactory.CreateScope();
                    var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                    var existingBlock = await uow.Blocks.Query()
                        .FirstOrDefaultAsync(b => b.UserId == viewerId && b.BlockedUserId == targetUser.Id);
                    if (existingBlock != null)
                    {
                        uow.Blocks.Remove(existingBlock);
                        await uow.CompleteAsync();
                    }
                }));
            }

            await Task.WhenAll(tasks);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[SyncRelationshipStatusWithAtProtoAsync] Error syncing relationship for {Did}", targetUser.Did);
        }
    }

    public async Task<bool> MergeDuplicateUsersAsync(string did)
    {
        if (string.IsNullOrEmpty(did)) return false;
        var users = await _unitOfWork.Users.Query()
            .Where(u => u.Did == did)
            .OrderBy(u => u.CreatedAt)
            .ToListAsync();

        if (users.Count <= 1) return false;

        var primary = users.First();
        var duplicates = users.Skip(1).ToList();

        _logger.LogInformation("[MergeDuplicateUsersAsync] Merging {Count} duplicates for DID {Did} into Primary {Id}", duplicates.Count, did, primary.Id);

        foreach (var dup in duplicates)
        {
            // Reassign Followers
            var followers = await _unitOfWork.Follows.Query().Where(f => f.FollowingId == dup.Id).ToListAsync();
            foreach (var f in followers)
            {
                if (!await _unitOfWork.Follows.IsFollowingAsync(f.FollowerId, primary.Id))
                {
                    f.FollowingId = primary.Id;
                    _unitOfWork.Follows.Update(f);
                }
                else _unitOfWork.Follows.Remove(f);
            }

            // Reassign Following
            var following = await _unitOfWork.Follows.Query().Where(f => f.FollowerId == dup.Id).ToListAsync();
            foreach (var f in following)
            {
                if (!await _unitOfWork.Follows.IsFollowingAsync(primary.Id, f.FollowingId))
                {
                    f.FollowerId = primary.Id;
                    _unitOfWork.Follows.Update(f);
                }
                else _unitOfWork.Follows.Remove(f);
            }

            // Reassign Posts
            var posts = await _unitOfWork.Posts.Query().Where(p => p.AuthorId == dup.Id).ToListAsync();
            foreach (var p in posts) { p.AuthorId = primary.Id; _unitOfWork.Posts.Update(p); }

            _unitOfWork.Users.Remove(dup);
        }

        await _unitOfWork.CompleteAsync();
        return true;
    }

    public async Task<bool> MergeDuplicateUsersBatchAsync(IEnumerable<string> dids)
    {
        var normalizedDids = dids.Select(d => d.ToLowerInvariant()).Distinct().ToList();
        if (!normalizedDids.Any()) return false;

        var allUsers = await _unitOfWork.Users.Query()
            .Where(u => !string.IsNullOrEmpty(u.Did) && normalizedDids.Contains(u.Did))
            .ToListAsync();

        var groups = allUsers.GroupBy(u => u.Did?.ToLower());
        bool anyMerged = false;

        foreach (var group in groups.Where(g => g.Count() > 1))
        {
            var did = group.Key;
            if (did != null && await MergeDuplicateUsersAsync(did)) anyMerged = true;
        }

        return anyMerged;
    }

    private static bool IsJwtValid(string? jwt, int skewSeconds = 60)
    {
        if (string.IsNullOrWhiteSpace(jwt)) return false;
        try
        {
            var handler = new JwtSecurityTokenHandler();
            if (!handler.CanReadToken(jwt)) return true;
            var token = handler.ReadJwtToken(jwt);
            return token.ValidTo > DateTime.UtcNow.AddSeconds(skewSeconds);
        }
        catch
        {
            return true;
        }
    }

    public async Task<string?> GetOrRefreshBlueskyTokenAsync(Guid userId, bool forceRefresh = false, CancellationToken ct = default)
    {
        // Fast path: token is still cached and valid (skipped if forceRefresh is requested)
        if (!forceRefresh)
        {
            var token = await _distributedCache.GetStringAsync($"BlueskyToken_{userId}", ct);
            if (!string.IsNullOrEmpty(token) && IsJwtValid(token)) return token;
        }

        // Slow path: we need to refresh. Use a per-user semaphore to avoid thundering herd.
        var semaphore = _tokenRefreshLocks.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
        
        // Wait up to 8s for the refresh lock.
        if (!await semaphore.WaitAsync(TimeSpan.FromSeconds(8), ct))
        {
            _logger.LogWarning("[GetOrRefreshBlueskyTokenAsync] Lock wait timeout for {UserId}. Serving cached token if available.", userId);
            var cachedToken = await _distributedCache.GetStringAsync($"BlueskyToken_{userId}", ct);
            if (!string.IsNullOrEmpty(cachedToken)) return cachedToken;
            return null;
        }
        try
        {
            // Double-check inside the lock — another concurrent waiter may have refreshed already
            var cachedToken = await _distributedCache.GetStringAsync($"BlueskyToken_{userId}");
            if (!string.IsNullOrEmpty(cachedToken) && IsJwtValid(cachedToken))
            {
                return cachedToken;
            }

            if (forceRefresh)
            {
                _logger.LogInformation("[GetOrRefreshBlueskyTokenAsync] Forced refresh requested for {UserId}.", userId);
            }

            var refreshToken = await _distributedCache.GetStringAsync($"BlueskyRefreshToken_{userId}");
            if (string.IsNullOrEmpty(refreshToken))
            {
                User? user = await _unitOfWork.Users.GetByIdAsync(userId);
                refreshToken = user?.BlueskyRefreshToken;
                if (!string.IsNullOrEmpty(refreshToken))
                {
                    _logger.LogInformation("[GetOrRefreshBlueskyTokenAsync] Cache miss for {UserId}, recovered refresh token from DB.", userId);
                }
            }

            if (string.IsNullOrEmpty(refreshToken)) return null;

            if (!forceRefresh)
            {
                var cooldown = await _distributedCache.GetStringAsync($"BlueskyRefreshCooldown_{userId}");
                if (!string.IsNullOrEmpty(cooldown))
                {
                    return null;
                }
            }

            try
            {
                using var httpClient = _httpClientFactory.CreateClient();
                httpClient.Timeout = TimeSpan.FromSeconds(12); // Hard cap — don't hang forever
                httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", refreshToken);
                httpClient.DefaultRequestHeaders.Add("User-Agent", "BSkyClone-Backend");

                // Resolve PDS dynamically for refresh
                var userLocal = await _unitOfWork.Users.GetByIdAsync(userId);
                if (userLocal == null || string.IsNullOrEmpty(userLocal.Did)) 
                {
                    _logger.LogWarning("[GetOrRefreshBlueskyTokenAsync] User {UserId} has no DID, cannot refresh.", userId);
                    return null;
                }

                var pdsUrl = "https://bsky.social"; // Default
                var resolvedPds = await _xrpcProxy.ResolvePdsEndpointAsync(userLocal.Did, forceRefresh, ct);
                if (!string.IsNullOrEmpty(resolvedPds)) pdsUrl = resolvedPds;

                // 8s limit for token refresh to allow sufficient WAN round-trip time
                using var refreshCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(refreshCts.Token, ct);

                var response = await httpClient.PostAsync($"{pdsUrl.TrimEnd('/')}/xrpc/com.atproto.server.refreshSession", null, linkedCts.Token);
                if (!response.IsSuccessStatusCode)
                {
                    var errorBody = await response.Content.ReadAsStringAsync();
                    _logger.LogWarning("[GetOrRefreshBlueskyTokenAsync] Failed to refresh Bluesky token for {UserId} at {PdsUrl}. Status: {Status}. Body: {Body}", userId, pdsUrl, response.StatusCode, errorBody);
                    
                    // If refresh failed with 401, the refresh token is likely invalid/expired.
                    if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized || response.StatusCode == System.Net.HttpStatusCode.BadRequest)
                    {
                        _logger.LogWarning("[GetOrRefreshBlueskyTokenAsync] Refresh token rejected for {UserId}. Clearing cache.", userId);
                        await _distributedCache.RemoveAsync($"BlueskyRefreshToken_{userId}");
                        await _distributedCache.RemoveAsync($"BlueskyToken_{userId}");
                    }
                    return null;
                }

                await using var stream = await response.Content.ReadAsStreamAsync();
                var session = await JsonSerializer.DeserializeAsync<JsonElement>(stream);
                if (session.ValueKind == JsonValueKind.Undefined || session.ValueKind == JsonValueKind.Null)
                {
                    _logger.LogWarning("[GetOrRefreshBlueskyTokenAsync] Received invalid JSON from PDS for {UserId}", userId);
                    return null;
                }

                string? nextAccessJwt = session.TryGetProperty("accessJwt", out var aj) ? aj.GetString() : null;
                string? nextRefreshJwt = session.TryGetProperty("refreshJwt", out var rj) ? rj.GetString() : null;
                string? sessionEmail = session.TryGetProperty("email", out var eml) ? eml.GetString() : null;

                if (string.IsNullOrEmpty(nextAccessJwt) || string.IsNullOrEmpty(nextRefreshJwt))
                {
                    _logger.LogWarning("[GetOrRefreshBlueskyTokenAsync] PDS response missing tokens for {UserId}. Response: {Content}", userId, session.GetRawText());
                    return null;
                }

                // AT Protocol access tokens expire in 2 hours; cache for max 110 minutes
                var accessCacheOptions = new DistributedCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(110)
                };
                var refreshCacheOptions = new DistributedCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(30) // Refresh tokens last up to 30-90 days
                };

                await _distributedCache.SetStringAsync($"BlueskyToken_{userId}", nextAccessJwt, accessCacheOptions);
                await _distributedCache.SetStringAsync($"BlueskyRefreshToken_{userId}", nextRefreshJwt, refreshCacheOptions);

                // Persist to DB for long-term recovery
                var userUpdate = await _unitOfWork.Users.GetByIdAsync(userId);
                if (userUpdate != null)
                {
                    userUpdate.BlueskyAccessToken = nextAccessJwt;
                    userUpdate.BlueskyRefreshToken = nextRefreshJwt;
                    // Sync real email from session if PDS provided it and local record is a placeholder
                    if (!string.IsNullOrEmpty(sessionEmail) &&
                        (string.IsNullOrEmpty(userUpdate.Email) || userUpdate.Email.EndsWith("@remote.bsky.social") || userUpdate.Email.StartsWith("did:")))
                    {
                        _logger.LogInformation("[GetOrRefreshBlueskyTokenAsync] Syncing real email {Email} for {UserId} from refreshSession.", sessionEmail, userId);
                        userUpdate.Email = sessionEmail;
                    }
                    await _unitOfWork.CompleteAsync();
                }

                return nextAccessJwt;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[GetOrRefreshBlueskyTokenAsync] Error refreshing Bluesky token for {UserId}", userId);
                try
                {
                    await _distributedCache.SetStringAsync($"BlueskyRefreshCooldown_{userId}", "1", new DistributedCacheEntryOptions
                    {
                        AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30)
                    });
                }
                catch { }
                return null;
            }
        }
        finally
        {
            semaphore.Release();
        }
    }

    /// <summary>
    /// Proactively refreshes the token if it's nearing expiry, without blocking the caller.
    /// </summary>
    public void BackgroundRefreshIfNeeded(Guid userId, string currentToken)
    {
        // Simple heuristic: if we retrieved a token, let's ensure it's fresh in the background
        // but only if a refresh isn't already flying.
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var distributedCache = scope.ServiceProvider.GetRequiredService<IDistributedCache>();
                var userService = scope.ServiceProvider.GetRequiredService<IUserService>();

                var cacheKey = $"BlueskyToken_LastBackgroundRefresh_{userId}";
                if (!string.IsNullOrEmpty(await distributedCache.GetStringAsync(cacheKey))) return;

                await userService.GetOrRefreshBlueskyTokenAsync(userId, forceRefresh: true);
                
                // Don't spam background refreshes; once every hour is plenty for proactive sync
                await distributedCache.SetStringAsync(cacheKey, "synced", new DistributedCacheEntryOptions 
                { 
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1) 
                });
            }
            catch { /* Silent */ }
        });
    }

    private void CreatePasswordHash(string password, out byte[] passwordHash, out byte[] passwordSalt)
    {
        using (var hmac = new HMACSHA512())
        {
            passwordSalt = hmac.Key;
            passwordHash = hmac.ComputeHash(Encoding.UTF8.GetBytes(password));
        }
    }

    private bool VerifyPasswordHash(string password, byte[] storedHash, byte[] storedSalt)
    {
        using (var hmac = new HMACSHA512(storedSalt))
        {
            var computedHash = hmac.ComputeHash(Encoding.UTF8.GetBytes(password));
            return computedHash.SequenceEqual(storedHash);
        }
    }

    private string GenerateTid()
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var random = RandomNumberGenerator.GetInt32(1000, 9999);
        return $"{timestamp}{random}";
    }

    private async Task<List<User>> GetRemoteSuggestionsAsync(int limit, Guid? viewerId = null)
    {
        try
        {
            string baseApiUrl = "https://api.bsky.app";
            var token = viewerId.HasValue ? await GetOrRefreshBlueskyTokenAsync(viewerId.Value) : null;
            if (string.IsNullOrEmpty(token)) baseApiUrl = "https://public.api.bsky.app";

            var url = $"{baseApiUrl}/xrpc/app.bsky.actor.getSuggestions?limit={limit}";

            using var client = _httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone-Backend");
            if (!string.IsNullOrEmpty(token)) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var response = await client.GetAsync(url, cts.Token);
            if (!response.IsSuccessStatusCode) return new List<User>();

            var content = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(content);
            var actors = doc.RootElement.GetProperty("actors");

            var actorDids = actors.EnumerateArray()
                .Where(a => a.TryGetProperty("did", out var d))
                .Select(a => a.GetProperty("did").GetString()!)
                .ToList();

            if (actorDids.Count > 0)
            {
                // await MergeDuplicateUsersBatchAsync(actorDids);
            }

            var users = new List<User>();
            var stubCache = new System.Collections.Concurrent.ConcurrentDictionary<string, User>(StringComparer.OrdinalIgnoreCase);
            
            // Use 'complete: false' to prevent ResolveStubRemoteProfileAsync from calling SaveChangesAsync internally for EVERY actor.
            // This turns 50 DB roundtrips into 1.
            var resolveTasks = actors.EnumerateArray().Select(async actor =>
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var scopedUserService = scope.ServiceProvider.GetRequiredService<IUserService>();
                    var u = await scopedUserService.ResolveStubRemoteProfileAsync(actor, new Dictionary<string, User>(stubCache), complete: false, viewerId: viewerId, mergeDuplicates: false);
                    if (u != null)
                    {
                        lock (users) users.Add(u);
                        stubCache.TryAdd(u.Did ?? "", u);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Error resolving suggested remote profile");
                }
            });

            await Task.WhenAll(resolveTasks);

            // BATCH SAVE: One roundtrip for all resolved stubs.
            await _unitOfWork.CompleteAsync();
            return users;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching remote suggestions");
            return new List<User>();
        }
    }

    public async Task<List<User>> GetProfilesAsync(IEnumerable<string> actors, Guid? viewerId = null)
    {
        var tasks = actors.Select(async actor => {
            using var scope = _scopeFactory.CreateScope();
            var userService = scope.ServiceProvider.GetRequiredService<IUserService>();
            var (user, _) = await userService.ResolveRemoteProfileAsync(actor, viewerId: viewerId);
            return user;
        });
        var results = await Task.WhenAll(tasks);
        return results.Where(r => r != null).Select(r => r!).ToList();
    }

    public async Task ProcessRemoteFollowAsync(string followerDid, string followedDid)
    {
        try
        {
            var recipient = await _unitOfWork.Users.GetByDidAsync(followedDid);
            if (recipient == null) return;

            var sender = await _unitOfWork.Users.GetByDidAsync(followerDid);
            if (sender == null)
            {
                // Create stub for remote follower
                sender = new User
                {
                    Id = Guid.NewGuid(),
                    Did = followerDid,
                    Handle = followerDid,
                    Username = followerDid,
                    Email = $"{followerDid}@placeholder.com",
                    PasswordHash = "remote",
                    Salt = "remote",
                    IsVerified = false,
                    CreatedAt = DateTime.UtcNow
                };
                await _unitOfWork.Users.AddAsync(sender);
                await _unitOfWork.CompleteAsync();
                
                // Proactively resolve profile with its own scope
                _ = Task.Run(async () => {
                    try {
                        using var scope = _scopeFactory.CreateScope();
                        var userService = scope.ServiceProvider.GetRequiredService<IUserService>();
                        await userService.ResolveRemoteProfileAsync(followerDid);
                    } catch { }
                });
            }

            if (sender.Id == recipient.Id) return;

            // Check if notification already exists for this follower in the last 24h
            var last24h = DateTime.UtcNow.AddDays(-1);
            var existing = await _unitOfWork.Notifications.Query()
                .AnyAsync(n => n.RecipientId == recipient.Id && n.SenderId == sender.Id && n.Type == "follow" && n.CreatedAt > last24h);
            
            if (existing) return;

            var notification = new Notification
            {
                Id = Guid.NewGuid(),
                Tid = ProtocolUtils.GenerateTid(),
                Type = "follow",
                SenderId = sender.Id,
                RecipientId = recipient.Id,
                IsRead = false,
                CreatedAt = DateTime.UtcNow
            };

            using var scope = _scopeFactory.CreateScope();
            var notificationService = scope.ServiceProvider.GetRequiredService<INotificationService>();
            await notificationService.CreateNotificationAsync(notification);
            _logger.LogInformation("Follow notification created and broadcasted for {RecipientDid} from {FollowerDid}", followedDid, followerDid);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing remote follow for {Downstream}", followedDid);
        }
    }

    public async Task<ProxyResponse> GetPreferencesRawAsync(string did, string token)
    {
        return await _xrpcProxy.ProxyRequestAsync(did, "app.bsky.actor.getPreferences", new Dictionary<string, string?>(), token);
    }

    public async Task<string?> GetResolvedPdsAsync(string did, bool forceRefresh = false)
    {
        return await _xrpcProxy.ResolvePdsEndpointAsync(did, forceRefresh);
    }
}

public class RemoteFollowsResult
{
    public List<User> Users { get; set; } = new();
    public List<string> Dids { get; set; } = new();
    public string? Cursor { get; set; }
}

public class ResolvedProfileResultDto
{
    public User? User { get; set; }
    public UserRelationshipStatusDto? Status { get; set; }
}
