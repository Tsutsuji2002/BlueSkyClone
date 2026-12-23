using System;
using System.Net.Http;
using BSkyClone.Lexicons.App.Bsky.Graph;

using BSkyClone.Lexicons.App.Bsky.Notification;
using BSkyClone.Lexicons.App.Bsky.Actor.Defs;
using BSkyClone.Lexicons.App.Bsky.Feed;
using BSkyClone.Lexicons.Com.Atproto.Server;
using BSkyClone.Lexicons.Com.Atproto.Repo;
using BSkyClone.Models;
using BSkyClone.Services;
using BSkyClone.UnitOfWork;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Security.Claims;
using BSkyClone.DTOs;
using Microsoft.Extensions.Caching.Distributed;

namespace BSkyClone.Controllers
{
    [ApiController]
    [Route("api/xrpc")]
    [Route("xrpc")]
    public class XrpcController : ControllerBase
    {
        private readonly IAuthService _authService;
        private readonly IPostService _postService;
        private readonly INotificationService _notificationService;
        private readonly IListService _listService;
        private readonly IUserService _userService;
        private readonly IRepoManager _repoManager;
        private readonly ILabelingService _labelingService;
        private readonly IUnitOfWork _unitOfWork;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IDistributedCache _cache;
        private readonly IFeedService _feedService;
        private readonly IXrpcProxyService _xrpcProxy;
        private readonly ILogger<XrpcController> _logger;

        public XrpcController(
            IAuthService authService, 
            IPostService postService,
            INotificationService notificationService,
            IListService listService,
            IUserService userService,
            IRepoManager repoManager,
            ILabelingService labelingService,
            IUnitOfWork unitOfWork,
            IHttpClientFactory httpClientFactory,
            IDistributedCache cache,
            IFeedService feedService,
            IXrpcProxyService xrpcProxy,
            ILogger<XrpcController> logger)
        {
            _authService = authService;
            _postService = postService;
            _notificationService = notificationService;
            _listService = listService;
            _userService = userService;
            _repoManager = repoManager;
            _labelingService = labelingService;
            _unitOfWork = unitOfWork;
            _httpClientFactory = httpClientFactory;
            _cache = cache;
            _feedService = feedService;
            _xrpcProxy = xrpcProxy;
            _logger = logger;
        }

        [Authorize]
        [HttpGet("com.atproto.server.getAccount")]
        public async Task<IActionResult> GetAccount()
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                    return Unauthorized();

                var user = await _userService.GetUserByIdAsync(userId);
                if (user == null) return NotFound(new { error = "AccountNotFound" });

                // For Bluesky/ATProto users, proxy to their PDS to get actual real values
                if (!string.IsNullOrEmpty(user.Did) && !string.IsNullOrEmpty(user.BlueskyAccessToken))
                {
                    var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId);
                    var proxyResult = await _xrpcProxy
                        .ProxyRequestAsync(user.Did, "com.atproto.server.getAccount",
                            new Dictionary<string, string?>(), token, "GET", null, userId);

                    if (proxyResult.Success)
                    {
                        using var doc = JsonDocument.Parse(proxyResult.Content);
                        var root = doc.RootElement;
                        var pdsEmail = root.TryGetProperty("email", out var emailProp) ? emailProp.GetString() : null;
                        var pdsEmailConfirmed = root.TryGetProperty("emailConfirmed", out var confProp) && confProp.GetBoolean();

                        bool changed = false;
                        if (!string.IsNullOrEmpty(pdsEmail) && pdsEmail != user.Email)
                        {
                            user.Email = pdsEmail;
                            changed = true;
                        }
                        if (pdsEmailConfirmed != user.EmailConfirmed)
                        {
                            user.EmailConfirmed = pdsEmailConfirmed;
                            changed = true;
                        }

                        if (changed)
                        {
                            _unitOfWork.Users.Update(user);
                            await _unitOfWork.CompleteAsync();
                        }

                        return Content(proxyResult.Content, "application/json");
                    }

                    _logger.LogWarning("[GetAccount] PDS returned {Status}: {Content}", proxyResult.StatusCode, proxyResult.Content);
                }

                return Ok(new GetAccountResponse
                {
                    Email = user.Email ?? "",
                    EmailConfirmed = user.EmailConfirmed,
                    Handle = user.Handle,
                    Did = user.Did ?? ""
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in getAccount XRPC");
                return StatusCode(500, new { error = "InternalError" });
            }
        }

        [Authorize]
        [HttpPost("com.atproto.server.requestEmailUpdate")]
        public IActionResult RequestEmailUpdate()
        {
            // In a real PDS, this would send an email with a token.
            // For BSkyClone, we'll return that a token is required (which the frontend can handle)
            // or just allow direct updates if we want to skip the "email verify" complexity for now.
            // The lexicon says it returns { tokenRequired: boolean }
            return Ok(new RequestEmailUpdateResponse { TokenRequired = false });
        }

        [Authorize]
        [HttpPost("com.atproto.server.requestEmailConfirmation")]
        public async Task<IActionResult> RequestEmailConfirmation()
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                    return Unauthorized();

                var user = await _userService.GetUserByIdAsync(userId);
                if (user == null) return NotFound(new { error = "AccountNotFound" });

                // For Bluesky/ATProto users, proxy this to their PDS
                if (!string.IsNullOrEmpty(user.Did) && !string.IsNullOrEmpty(user.BlueskyAccessToken))
                {
                    // forceRefresh: true ensures a PDS refreshSession call fires,
                    // which returns the real email and our UserService fix saves it to the DB
                    var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId, forceRefresh: true);

                    // Sync real email from PDS getAccount info on-the-fly if needed
                    var getAccountResult = await _xrpcProxy
                        .ProxyRequestAsync(user.Did, "com.atproto.server.getAccount",
                            new Dictionary<string, string?>(), token, "GET", null, userId);

                    if (getAccountResult.Success)
                    {
                        using var doc = JsonDocument.Parse(getAccountResult.Content);
                        var root = doc.RootElement;
                        var pdsEmail = root.TryGetProperty("email", out var emailProp) ? emailProp.GetString() : null;
                        var pdsEmailConfirmed = root.TryGetProperty("emailConfirmed", out var confProp) && confProp.GetBoolean();

                        bool changed = false;
                        if (!string.IsNullOrEmpty(pdsEmail) && pdsEmail != user.Email)
                        {
                            user.Email = pdsEmail;
                            changed = true;
                        }
                        if (pdsEmailConfirmed != user.EmailConfirmed)
                        {
                            user.EmailConfirmed = pdsEmailConfirmed;
                            changed = true;
                        }

                        if (changed)
                        {
                            _unitOfWork.Users.Update(user);
                            await _unitOfWork.CompleteAsync();
                        }
                    }

                    var proxyResult = await _xrpcProxy
                        .ProxyRequestAsync(user.Did, "com.atproto.server.requestEmailConfirmation",
                            new Dictionary<string, string?>(), token, "POST", null, userId);

                    if (proxyResult.Success)
                        return Ok(new { email = user.Email });

                    _logger.LogWarning("[RequestEmailConfirmation] PDS returned {Status}: {Content}", proxyResult.StatusCode, proxyResult.Content);
                    return StatusCode(proxyResult.StatusCode, proxyResult.Content);
                }

                // For local users: no email sending infrastructure — return a stub OK
                return Ok(new { email = user.Email });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in requestEmailConfirmation XRPC");
                return StatusCode(500, new { error = "InternalError" });
            }
        }

        [Authorize]
        [HttpPost("com.atproto.server.confirmEmail")]
        public async Task<IActionResult> ConfirmEmail([FromBody] JsonElement body)
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                    return Unauthorized();

                var user = await _userService.GetUserByIdAsync(userId);
                if (user == null) return NotFound(new { error = "AccountNotFound" });

                // For Bluesky/ATProto users, proxy this to their PDS
                if (!string.IsNullOrEmpty(user.Did) && !string.IsNullOrEmpty(user.BlueskyAccessToken))
                {
                    // forceRefresh: true forces a PDS refreshSession call which returns the real email;
                    // UserService captures and saves it to DB before we re-fetch the user below
                    var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId, forceRefresh: true);

                    // Re-fetch user from DB to get any email that was synced during token refresh
                    user = await _userService.GetUserByIdAsync(userId) ?? user;
                    string realEmail = user.Email ?? "";

                    // If still a placeholder, do a direct getAccount call as last resort
                    if (string.IsNullOrEmpty(realEmail) || realEmail.EndsWith("@remote.bsky.social") || realEmail.StartsWith("did:"))
                    {
                        _logger.LogWarning("[ConfirmEmail] Email is still a placeholder after token refresh. Attempting getAccount lookup.");
                        var getAccountResult = await _xrpcProxy
                            .ProxyRequestAsync(user.Did!, "com.atproto.server.getAccount",
                                new Dictionary<string, string?>(), token, "GET", null, userId);

                        if (getAccountResult.Success)
                        {
                            using var doc = JsonDocument.Parse(getAccountResult.Content);
                            var root = doc.RootElement;
                            var pdsEmail = root.TryGetProperty("email", out var emailProp) ? emailProp.GetString() : null;
                            if (!string.IsNullOrEmpty(pdsEmail))
                            {
                                realEmail = pdsEmail;
                                user.Email = pdsEmail;
                                _unitOfWork.Users.Update(user);
                                await _unitOfWork.CompleteAsync();
                                _logger.LogInformation("[ConfirmEmail] Resolved email via getAccount: {Email}", pdsEmail);
                            }
                        }
                        else
                        {
                            _logger.LogWarning("[ConfirmEmail] getAccount also failed: {Status} {Content}", getAccountResult.StatusCode, getAccountResult.Content);
                        }
                    }

                    // Forward the body, but overwrite "email" with the real/authoritative email
                    var dict = new Dictionary<string, object?>();
                    if (body.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in body.EnumerateObject())
                            dict[prop.Name] = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : (object?)prop.Value.GetRawText();
                    }
                    dict["email"] = realEmail;
                    _logger.LogInformation("[ConfirmEmail] Final email in proxy payload: {Email}", realEmail);

                    var proxyResult = await _xrpcProxy
                        .ProxyRequestAsync(user.Did!, "com.atproto.server.confirmEmail",
                            new Dictionary<string, string?>(), token, "POST", (object?)dict, userId);

                    _logger.LogInformation("[ConfirmEmail] PDS result: {Success} {Status} {Content}",
                        proxyResult.Success, proxyResult.StatusCode, proxyResult.Content);

                    if (proxyResult.Success)
                    {
                        user.EmailConfirmed = true;
                        _unitOfWork.Users.Update(user);
                        await _unitOfWork.CompleteAsync();
                        return Ok(new { email = user.Email });
                    }

                    return StatusCode(proxyResult.StatusCode, proxyResult.Content);
                }

                // Local user: just mark confirmed
                user.EmailConfirmed = true;
                _unitOfWork.Users.Update(user);
                await _unitOfWork.CompleteAsync();
                return Ok(new { email = user.Email });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in confirmEmail XRPC");
                return StatusCode(500, new { error = "InternalError" });
            }
        }

        [Authorize]
        [HttpPost("com.atproto.server.updateEmail")]
        public async Task<IActionResult> UpdateEmail([FromBody] UpdateEmailRequest request)
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                    return Unauthorized();

                // Map to internal UpdateAccountAsync
                await _userService.UpdateAccountAsync(userId, new DTOs.UpdateAccountRequest { Email = request.Email });
                return Ok();
            }
            catch (Exception ex)
            {
                return BadRequest(new { error = "UpdateFailed", message = ex.Message });
            }
        }

        [Authorize]
        [HttpPost("com.atproto.server.updatePassword")]
        public async Task<IActionResult> UpdatePassword([FromBody] UpdatePasswordRequest request)
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                    return Unauthorized();

                // Note: ATProto updatePassword lexicon doesn't explicitly pass current password, 
                // but our UpdateAccountAsync requires it if we follow sensitive change rules.
                // However, for pure ATProto compatibility, if the user is authorized, we might allow it.
                // BUT, safety first.
                
                await _userService.UpdateAccountAsync(userId, new DTOs.UpdateAccountRequest { NewPassword = request.Password });
                return Ok();
            }
            catch (Exception ex)
            {
                return BadRequest(new { error = "UpdateFailed", message = ex.Message });
            }
        }

        [HttpPost("com.atproto.server.deleteSession")]
        public IActionResult DeleteSession()
        {
            return Ok();
        }

        [HttpPost("com.atproto.server.createSession")]
        public async Task<IActionResult> CreateSession([FromBody] CreateSessionRequest request)
        {
            // ... existing login logic ...
            var loginRequest = new DTOs.LoginRequest(request.Identifier, request.Password);
            try
            {
                var authResponse = await _authService.LoginAsync(loginRequest);
                if (authResponse == null) return Unauthorized(new { error = "AuthFailed", message = "Invalid identifier or password" });
                var response = new CreateSessionResponse
                {
                    AccessJwt = authResponse.Token,
                    RefreshJwt = authResponse.RefreshToken,
                    Handle = authResponse.User.Handle,
                    Did = authResponse.User.Did ?? "",
                    Email = authResponse.User.Email,
                    User = authResponse.User,
                    Settings = authResponse.Settings
                };

                return Ok(response);
            }
            catch (UnauthorizedAccessException ex)
            {
                return Unauthorized(new { error = "AuthFailed", message = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating session for {Identifier}", request.Identifier);
                return StatusCode(500, new { error = "InternalError", message = ex.Message });
            }
        }

        [Authorize]
        [HttpPost("com.atproto.repo.createRecord")]
        public async Task<IActionResult> CreateRecord([FromBody] CreateRecordRequest request)
        {
            try
            {
                _logger.LogInformation("XRPC CreateRecord request received: {Repo}, {Collection}", request.Repo, request.Collection);
                var userDid = User.FindFirst("did")?.Value;
                var userHandle = User.FindFirst("handle")?.Value;
                var userIdStr = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                
                bool isAuthorizedRepo = (!string.IsNullOrEmpty(userDid) && request.Repo == userDid) || 
                                        (!string.IsNullOrEmpty(userHandle) && request.Repo == userHandle) || 
                                        (!string.IsNullOrEmpty(userIdStr) && request.Repo == userIdStr);

                if (string.IsNullOrEmpty(userIdStr) || !isAuthorizedRepo)
                {
                    return Unauthorized(new { error = "InvalidRepo", message = "You can only create records in your own repo" });
                }

                var rkey = request.Rkey ?? _postService.GenerateTid();
                
                if (!Guid.TryParse(userIdStr, out var userId))
                    return Unauthorized(new { error = "AuthFailed", message = "Invalid user ID" });
                
                _logger.LogInformation("Creating record {Collection}/{Rkey} for {Did}", request.Collection, rkey, userDid);

                // 1. Store in Repo Storage (Source of Truth)
                var cid = await _repoManager.CreateRecordAsync(userDid ?? userHandle ?? userIdStr!, request.Collection, request.Record);

                // 3. Indexing Layer (SQL)
                if (request.Collection == "app.bsky.feed.post")
                {
                    var postRecordRaw = request.Record.ToString()!;
                    var postRecord = JsonSerializer.Deserialize<Lexicons.App.Bsky.Feed.Post>(postRecordRaw);
                    
                    if (postRecord != null)
                    {
                        // Map Lexicon Post to internal CreatePostRequest
                        var internalRequest = new DTOs.CreatePostRequest
                        {
                            Content = postRecord.Text,
                        };

                        // Robust Reply Handling
                        if (postRecord.Reply != null)
                        {
                            var parentUri = postRecord.Reply.Parent?.Uri;
                            if (!string.IsNullOrEmpty(parentUri))
                            {
                                var parentTid = parentUri.Split('/').LastOrDefault();
                                if (!string.IsNullOrEmpty(parentTid))
                                {
                                    var parentPost = await _postService.GetPostByTidAsync(parentTid);
                                    if (parentPost != null) internalRequest.ReplyToPostId = parentPost.Id.ToString();
                                }
                            }

                            var rootUri = postRecord.Reply.Root?.Uri;
                            if (!string.IsNullOrEmpty(rootUri))
                            {
                                var rootTid = rootUri.Split('/').LastOrDefault();
                                if (!string.IsNullOrEmpty(rootTid))
                                {
                                    var rootPost = await _postService.GetPostByTidAsync(rootTid);
                                    if (rootPost != null) internalRequest.RootPostId = rootPost.Id.ToString();
                                }
                            }
                        }

                        // Handle Embeds
                        using var doc = JsonDocument.Parse(postRecordRaw);
                        if (doc.RootElement.TryGetProperty("embed", out var embed) && embed.TryGetProperty("$type", out var typeProp))
                        {
                            var type = typeProp.GetString();

                            if (type == "app.bsky.embed.images" && embed.TryGetProperty("images", out var imagesProp))
                            {
                                internalRequest.PreUploadedImageUrls = new List<string>();
                                internalRequest.PreUploadedAltTexts = new List<string>();
                                
                                foreach (var img in imagesProp.EnumerateArray())
                                {
                                    if (img.TryGetProperty("image", out var imageBlob) && imageBlob.TryGetProperty("ref", out var imageRef) && imageRef.TryGetProperty("$link", out var linkProp))
                                    {
                                        internalRequest.PreUploadedImageUrls.Add(linkProp.GetString() ?? "");
                                    }
                                    
                                    if (img.TryGetProperty("alt", out var altProp))
                                    {
                                        internalRequest.PreUploadedAltTexts.Add(altProp.GetString() ?? "");
                                    }
                                    else 
                                    {
                                        internalRequest.PreUploadedAltTexts.Add("");
                                    }
                                }
                            }
                            else if (type == "app.bsky.embed.video" && embed.TryGetProperty("video", out var videoBlob) && videoBlob.TryGetProperty("ref", out var videoRef) && videoRef.TryGetProperty("$link", out var linkProp))
                            {
                                internalRequest.PreUploadedVideoUrl = linkProp.GetString();
                            }
                            else if (type == "app.bsky.embed.external" && embed.TryGetProperty("external", out var externalProp))
                            {
                                if (externalProp.TryGetProperty("uri", out var uriProp)) internalRequest.LinkPreviewUrl = uriProp.GetString();
                                if (externalProp.TryGetProperty("title", out var titleProp)) internalRequest.LinkPreviewTitle = titleProp.GetString();
                                if (externalProp.TryGetProperty("description", out var descProp)) internalRequest.LinkPreviewDescription = descProp.GetString();
                                
                                try 
                                { 
                                    if (!string.IsNullOrEmpty(internalRequest.LinkPreviewUrl))
                                    {
                                        var uri = new Uri(internalRequest.LinkPreviewUrl);
                                        internalRequest.LinkPreviewDomain = uri.Host.Replace("www.", "");
                                    }
                                } catch { }

                                if (externalProp.TryGetProperty("thumb", out var thumbBlob) && thumbBlob.TryGetProperty("ref", out var thumbRef) && thumbRef.TryGetProperty("$link", out var thumbLinkProp))
                                {
                                    internalRequest.LinkPreviewImage = thumbLinkProp.GetString();
                                }
                            }
                        }
                        
                        await _postService.CreatePostAsync(userId, internalRequest);
                    }
                }

                _logger.LogInformation("Successfully created record for {Did}", userDid ?? userIdStr);
                return Ok(new CreateRecordResponse
                {
                    Uri = $"at://{userDid ?? userIdStr}/{request.Collection}/{rkey}",
                    Cid = cid
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in CreateRecord XRPC. Request Repo: {Repo}, Collection: {Collection}", request.Repo, request.Collection);
                return StatusCode(500, new { error = "InternalError", message = ex.Message });
            }
        }

        [AllowAnonymous]
        [HttpPost("com.atproto.server.refreshSession")]
        public async Task<IActionResult> RefreshSession()
        {
            try
            {
                var authHeader = Request.Headers["Authorization"].ToString();
                if (string.IsNullOrEmpty(authHeader) || !authHeader.StartsWith("Bearer "))
                    return Unauthorized(new { error = "AuthenticationRequired" });

                var refreshToken = authHeader.Replace("Bearer ", "");
                var authResponse = await _authService.RefreshTokenAsync(refreshToken);

                if (authResponse == null)
                    return Unauthorized(new { error = "ExpiredToken", message = "Token is invalid or expired" });

                return Ok(new RefreshSessionResponse
                {
                    AccessJwt = authResponse.Token,
                    RefreshJwt = authResponse.RefreshToken,
                    Handle = authResponse.User.Handle,
                    Did = authResponse.User.Did ?? "",
                    DidDoc = new { }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error refreshing session");
                return StatusCode(500, new { error = "InternalError" });
            }
        }

        [Authorize]
        [HttpGet("app.bsky.feed.getTimeline")]
        public async Task<IActionResult> GetTimeline(
            [FromQuery] string? algorithm = null, 
            [FromQuery] int limit = 30, 
            [FromQuery] string? cursor = null)
        {
            try
            {
                var userIdStr = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId)) 
                    return Unauthorized();

                var skip = 0;
                if (!string.IsNullOrEmpty(cursor) && int.TryParse(cursor, out var skipVal))
                {
                    skip = skipVal;
                }

                _logger.LogInformation("XRPC GetTimeline for {UserId}, skip={Skip}, limit={Limit}", userId, skip, limit);

                var pagedResult = await _postService.GetTimelineAsync(userId, skip, limit);
                
                var feed = pagedResult.Posts.Select(p => new Lexicons.App.Bsky.Feed.FeedViewPost
                {
                    Post = new Lexicons.App.Bsky.Feed.PostView
                    {
                        Uri = p.Uri ?? $"at://{p.Author?.Did ?? "unknown"}/app.bsky.feed.post/{p.Tid}",
                        Cid = p.Cid ?? p.Id.ToString(), 
                        Author = new Lexicons.App.Bsky.Actor.Defs.ProfileViewBasic
                        {
                            Did = p.Author?.Did ?? "",
                            Handle = p.Author?.Handle ?? "unknown",
                            DisplayName = p.Author?.DisplayName,
                            Avatar = p.Author?.AvatarUrl,
                        },
                        Record = new Dictionary<string, object>
                        {
                            { "text", p.Content ?? "" },
                            { "createdAt", p.CreatedAt?.ToString("o") ?? "" },
                            { "$type", "app.bsky.feed.post" }
                        },
                        ReplyCount = p.RepliesCount,
                        RepostCount = p.RepostsCount,
                        LikeCount = p.LikesCount,
                        IndexedAt = p.CreatedAt?.ToString("o") ?? DateTime.UtcNow.ToString("o"),
                        Viewer = new Lexicons.App.Bsky.Feed.ViewerState
                        {
                            Like = p.Viewer?.Like,
                            Repost = p.Viewer?.Repost
                        }
                    },
                    Reason = p.IsPinned ? new { @type = "app.bsky.feed.defs#reasonPin" } :
                             (p.RepostedBy != null ? (object)new {
                                 @type = "app.bsky.feed.defs#reasonRepost",
                                 by = new {
                                     did = p.RepostedBy.Did,
                                     handle = p.RepostedBy.Handle,
                                     displayName = p.RepostedBy.DisplayName,
                                     avatar = p.RepostedBy.AvatarUrl,
                                     indexedAt = DateTime.UtcNow.ToString("o")
                                 },
                                 indexedAt = DateTime.UtcNow.ToString("o")
                             } : null)
                }).ToList();

                return Ok(new Lexicons.App.Bsky.Feed.GetTimelineResponse
                {
                    Feed = feed,
                    Cursor = pagedResult.Cursor ?? (skip + limit).ToString()
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "XRPC GetTimeline error");
                return Ok(new Lexicons.App.Bsky.Feed.GetTimelineResponse { Feed = new List<Lexicons.App.Bsky.Feed.FeedViewPost>() });
            }
        }


        [Authorize]
        [HttpGet("app.bsky.actor.getPreferences")]
        public async Task<IActionResult> GetPreferences()
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                    return Unauthorized();

                var settings = await _userService.GetSettingsAsync(userId);
                
                var preferences = new List<object>();

                // Map adultContentPref
                preferences.Add(new Dictionary<string, object>
                {
                    ["$type"] = "app.bsky.actor.defs#adultContentPref",
                    ["enabled"] = settings.EnableAdultContent ?? false
                });

                // Map contentLabelPref
                var labelMap = new (string Label, string? Value)[]
                {
                    ("porn", settings.AdultContentFilter),
                    ("sexual", settings.SexuallyExplicitFilter),
                    ("graphic-media", settings.GraphicMediaFilter),
                    ("nudity", settings.NonSexualNudityFilter)
                };
                foreach (var (label, val) in labelMap)
                {
                    if (!string.IsNullOrEmpty(val))
                    {
                        preferences.Add(new Dictionary<string, object>
                        {
                            ["$type"] = "app.bsky.actor.defs#contentLabelPref",
                            ["label"] = label,
                            ["visibility"] = val == "show" ? "ignore" : val
                        });
                    }
                }

                // Map bskyAppStatePref (logged-out visibility)
                preferences.Add(new Dictionary<string, object>
                {
                    ["$type"] = "app.bsky.actor.defs#bskyAppStatePref",
                    ["loggedOutVisibility"] = settings.RequireLogoutVisibility ?? false
                });

                // Map postInteractionSettingsPref
                var interactionPref = new Dictionary<string, object?>
                {
                    ["$type"] = "app.bsky.actor.defs#postInteractionSettingsPref"
                };
                if (settings.DefaultReplyRestriction == "nobody" || settings.DefaultReplyRestriction == "none")
                {
                    interactionPref["threadgateAllowRules"] = new List<object>();
                }
                else if (!string.IsNullOrEmpty(settings.DefaultReplyRestriction) && settings.DefaultReplyRestriction != "anyone")
                {
                    var rules = new List<object>();
                    foreach (var part in settings.DefaultReplyRestriction.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (part == "mentioned") rules.Add(new Dictionary<string, object> { ["$type"] = "app.bsky.feed.threadgate#mentionRule" });
                        else if (part == "following") rules.Add(new Dictionary<string, object> { ["$type"] = "app.bsky.feed.threadgate#followingRule" });
                        else if (part == "followers") rules.Add(new Dictionary<string, object> { ["$type"] = "app.bsky.feed.threadgate#followerRule" });
                        else if (part.StartsWith("list:", StringComparison.OrdinalIgnoreCase))
                            rules.Add(new Dictionary<string, object> { ["$type"] = "app.bsky.feed.threadgate#listRule", ["list"] = part.Substring(5) });
                    }
                    interactionPref["threadgateAllowRules"] = rules;
                }
                interactionPref["postgateEmbeddingRules"] = settings.DefaultAllowQuotes == false
                    ? new List<object> { new Dictionary<string, object> { ["$type"] = "app.bsky.feed.postgate#disableRule" } }
                    : new List<object>();
                preferences.Add(interactionPref);

                return Ok(new { preferences });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in getPreferences XRPC");
                return StatusCode(500, new { error = "InternalError" });
            }
        }

        [Authorize]
        [HttpPost("app.bsky.actor.putPreferences")]
        public async Task<IActionResult> PutPreferences([FromBody] JsonElement request)
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                    return Unauthorized();

                if (!request.TryGetProperty("preferences", out var prefsProp) || prefsProp.ValueKind != JsonValueKind.Array)
                    return BadRequest(new { error = "InvalidRequest", message = "Preferences array required" });

                var settingsUpdate = new UserSettingDto();
                
                foreach (var pref in prefsProp.EnumerateArray())
                {
                    if (pref.TryGetProperty("$type", out var typeProp))
                    {
                        var type = typeProp.GetString();
                        if (type == "app.bsky.actor.defs#adultContentPref" && pref.TryGetProperty("enabled", out var enabledProp))
                        {
                            if (enabledProp.ValueKind == JsonValueKind.True || enabledProp.ValueKind == JsonValueKind.False)
                                settingsUpdate = settingsUpdate with { EnableAdultContent = enabledProp.GetBoolean() };
                        }
                        else if (type == "app.bsky.actor.defs#contentLabelPref" &&
                                 pref.TryGetProperty("label", out var labelProp) &&
                                 pref.TryGetProperty("visibility", out var visProp))
                        {
                            var labelerDid = pref.TryGetProperty("labelerDid", out var ldProp) ? ldProp.GetString() : null;
                            if (!string.IsNullOrEmpty(labelerDid) && labelerDid != "did:plc:ar7c4by46qjdydhdevvrndac")
                                continue;

                            var rawVis = visProp.GetString()?.ToLowerInvariant();
                            var mappedVis = rawVis switch
                            {
                                "hide" => "hide",
                                "warn" => "warn",
                                "show" or "ignore" => "show",
                                _ => null
                            };
                            if (mappedVis == null) continue;

                            var label = labelProp.GetString();
                            settingsUpdate = label switch
                            {
                                "porn" => settingsUpdate with { AdultContentFilter = mappedVis },
                                "sexual" => settingsUpdate with { SexuallyExplicitFilter = mappedVis },
                                "graphic-media" => settingsUpdate with { GraphicMediaFilter = mappedVis },
                                "nudity" => settingsUpdate with { NonSexualNudityFilter = mappedVis },
                                _ => settingsUpdate
                            };
                        }
                        else if (type == "app.bsky.actor.defs#bskyAppStatePref" && pref.TryGetProperty("loggedOutVisibility", out var lovProp))
                        {
                            if (lovProp.ValueKind == JsonValueKind.True || lovProp.ValueKind == JsonValueKind.False)
                                settingsUpdate = settingsUpdate with { RequireLogoutVisibility = lovProp.GetBoolean() };
                            else
                                settingsUpdate = settingsUpdate with { RequireLogoutVisibility = lovProp.GetString() == "hide" };
                        }
                        else if (type == "app.bsky.actor.defs#postInteractionSettingsPref")
                        {
                            if (pref.TryGetProperty("threadgateAllowRules", out var rulesProp))
                            {
                                if (rulesProp.ValueKind == JsonValueKind.Array)
                                {
                                    if (rulesProp.GetArrayLength() == 0)
                                    {
                                        settingsUpdate = settingsUpdate with { DefaultReplyRestriction = "nobody" };
                                    }
                                    else
                                    {
                                        var parts = new List<string>();
                                        foreach (var rule in rulesProp.EnumerateArray())
                                        {
                                            var rType = rule.TryGetProperty("$type", out var rt) ? rt.GetString() : null;
                                            if (rType == "app.bsky.feed.threadgate#mentionRule") parts.Add("mentioned");
                                            else if (rType == "app.bsky.feed.threadgate#followingRule") parts.Add("following");
                                            else if (rType == "app.bsky.feed.threadgate#followerRule") parts.Add("followers");
                                            else if (rType == "app.bsky.feed.threadgate#listRule" && rule.TryGetProperty("list", out var lp) && !string.IsNullOrEmpty(lp.GetString()))
                                                parts.Add($"list:{lp.GetString()}");
                                        }
                                        settingsUpdate = settingsUpdate with { DefaultReplyRestriction = parts.Count > 0 ? string.Join(",", parts) : "anyone" };
                                    }
                                }
                                else
                                {
                                    settingsUpdate = settingsUpdate with { DefaultReplyRestriction = "anyone" };
                                }
                            }

                            if (pref.TryGetProperty("postgateEmbeddingRules", out var embedProp) && embedProp.ValueKind == JsonValueKind.Array)
                            {
                                bool disableQuotes = embedProp.EnumerateArray().Any(r =>
                                    r.TryGetProperty("$type", out var rt) && rt.GetString() == "app.bsky.feed.postgate#disableRule");
                                settingsUpdate = settingsUpdate with { DefaultAllowQuotes = !disableQuotes };
                            }
                        }
                    }
                }

                await _userService.UpdateSettingsAsync(userId, settingsUpdate);
                return Ok();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in putPreferences XRPC");
                return StatusCode(500, new { error = "InternalError" });
            }
        }

        [AllowAnonymous]
        [HttpGet("app.bsky.unspecced.getSuggestedAccounts")]
        public async Task<IActionResult> GetSuggestedAccounts()
        {
            try
            {
                using var client = _httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(1.5);
                var queryString = Request.QueryString.Value;
                var url = $"https://api.bsky.app/xrpc/app.bsky.unspecced.getSuggestedAccounts{queryString}";

                var response = await client.GetAsync(url);
                if (response.IsSuccessStatusCode)
                {
                    var content = await response.Content.ReadAsStringAsync();
                    return Content(content, "application/json");
                }
                
                _logger.LogWarning("[GetSuggestedAccounts] Proxy failed with {Status}, falling back to getSuggestions", response.StatusCode);
                return await GetSuggestions(50, null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error proxying getSuggestedAccounts");
                return await GetSuggestions(50, null);
            }
        }

        [AllowAnonymous]
        [HttpGet("app.bsky.unspecced.getSuggestedUsersForExplore")]
        public async Task<IActionResult> GetSuggestedUsersForExplore([FromQuery] string? category = null, [FromQuery] int limit = 25, [FromQuery] string? cursor = null)
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                string? token = null;

                if (!string.IsNullOrEmpty(userIdStr) && Guid.TryParse(userIdStr, out var userId))
                {
                    token = await _userService.GetOrRefreshBlueskyTokenAsync(userId);
                }

                if (string.IsNullOrEmpty(token))
                {
                    var authHeader = Request.Headers["Authorization"].ToString();
                    token = authHeader.StartsWith("Bearer ") ? authHeader.Replace("Bearer ", "") : null;
                }

                var cacheKey = $"suggested_explore_v6_{userIdStr ?? (token != null ? "auth" : "anon")}_{category ?? "all"}_{limit}";

                var cached = await _cache.GetStringAsync(cacheKey);
                if (!string.IsNullOrEmpty(cached))
                {
                    return Content(cached, "application/json");
                }

                var queryParams = new List<KeyValuePair<string, string?>>
                {
                    new KeyValuePair<string, string?>("limit", limit.ToString())
                };
                if (!string.IsNullOrEmpty(category) && category != "all")
                {
                    queryParams.Add(new KeyValuePair<string, string?>("category", category));
                }

                // Try 1: Proxy using IXrpcProxyService to entoloma host with token if available
                var response = await _xrpcProxy.ProxyRequestAsync(
                    did: "https://entoloma.us-west.host.bsky.network",
                    nsid: "app.bsky.unspecced.getSuggestedUsersForExplore",
                    queryParams: queryParams,
                    token: token,
                    method: "GET"
                );

                if (!response.Success)
                {
                    // Fallback to api.bsky.app
                    response = await _xrpcProxy.ProxyRequestAsync(
                        did: "https://api.bsky.app",
                        nsid: "app.bsky.unspecced.getSuggestedUsersForExplore",
                        queryParams: queryParams,
                        token: token,
                        method: "GET"
                    );
                }

                if (response.Success && !string.IsNullOrEmpty(response.Content) && (response.Content.Contains("\"actors\":") || response.Content.Contains("\"suggestions\":")))
                {
                    await _cache.SetStringAsync(cacheKey, response.Content, new DistributedCacheEntryOptions
                    {
                        AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10)
                    });
                    return Content(response.Content, "application/json");
                }

                // Try 2: Unauthenticated proxy fallback to entoloma / api.bsky.app
                if (token != null)
                {
                    response = await _xrpcProxy.ProxyRequestAsync(
                        did: "https://entoloma.us-west.host.bsky.network",
                        nsid: "app.bsky.unspecced.getSuggestedUsersForExplore",
                        queryParams: queryParams,
                        token: null,
                        method: "GET"
                    );

                    if (response.Success && !string.IsNullOrEmpty(response.Content) && (response.Content.Contains("\"actors\":") || response.Content.Contains("\"suggestions\":")))
                    {
                        await _cache.SetStringAsync(cacheKey, response.Content, new DistributedCacheEntryOptions
                        {
                            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10)
                        });
                        return Content(response.Content, "application/json");
                    }
                }

                // Try 3: Search fallback
                using var client = _httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(5);

                var searchQuery = string.IsNullOrEmpty(category) || category == "all" ? "bsky" : category;
                if (searchQuery == "software-dev") searchQuery = "developer";

                var url = $"https://public.api.bsky.app/xrpc/app.bsky.actor.searchActors?q={Uri.EscapeDataString(searchQuery)}&limit={limit}";
                var searchResp = await client.GetAsync(url);

                if (searchResp.IsSuccessStatusCode)
                {
                    var content = await searchResp.Content.ReadAsStringAsync();
                    if (content.Contains("\"did\":\"") || content.Contains("\"handle\":\""))
                    {
                        await _cache.SetStringAsync(cacheKey, content, new DistributedCacheEntryOptions
                        {
                            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10)
                        });
                        return Content(content, "application/json");
                    }
                }

                return await GetSuggestions(limit, cursor);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in GetSuggestedUsersForExplore");
                return await GetSuggestions(limit, cursor);
            }
        }

        [AllowAnonymous]
        [HttpGet("app.bsky.actor.getSuggestions")]
        public async Task<IActionResult> GetSuggestions([FromQuery] int limit = 50, [FromQuery] string? cursor = null)
        {
            try
            {
                var userIdStr = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                Guid? viewerId = Guid.TryParse(userIdStr, out var vid) ? vid : null;
                

                var suggestions = await _userService.GetSuggestedUsersAsync(limit, viewerId);
                
                // If STILL empty, try one last time with a generic remote fetch to guarantee data
                if (suggestions.Count == 0)
                {
                    _logger.LogWarning("[GetSuggestions] Local suggests still empty, forcing a generic remote fetch.");
                    // We'll call GetProfilesAsync with some known popular actors as a hard seed
                    var seedActors = new[] { "bsky.app", "jay.bsky.team", "pfrazee.com", "why.bsky.team", "rose.bsky.team" };
                    suggestions = await _userService.GetProfilesAsync(seedActors, viewerId);
                }

                Dictionary<Guid, UserRelationshipStatusDto> relationshipStatuses = new();
                if (viewerId.HasValue && suggestions.Count > 0)
                {
                    relationshipStatuses = await _userService.GetInteractionStatusesAsync(viewerId.Value, suggestions.Select(u => u.Id));
                }

                var mappedActors = suggestions.Select(u => 
                {
                    var avatar = u.AvatarUrl;
                    if (!string.IsNullOrEmpty(avatar) && avatar.StartsWith("uploads/") && !avatar.StartsWith("/"))
                    {
                        avatar = "/" + avatar;
                    }

                    var statuses = relationshipStatuses.TryGetValue(u.Id, out var s) ? s : null;

                    return new ProfileView
                    {
                        Did = u.Did ?? "",
                        Handle = u.Handle ?? u.Did ?? "unknown",
                        DisplayName = u.DisplayName,
                        Description = u.Bio,
                        Avatar = avatar,
                        IndexedAt = u.CreatedAt?.ToString("o") ?? DateTime.UtcNow.ToString("o"),
                        Viewer = new Lexicons.App.Bsky.Actor.Defs.ViewerState 
                        { 
                            Muted = statuses?.IsMuted ?? false, 
                            BlockedBy = statuses?.IsBlockedBy ?? false,
                            Following = statuses?.FollowingReference,
                            Blocking = statuses?.BlockingReference
                        }
                    };
                }).ToList();
                
                Response.Headers.Append("X-Debug-Suggestions", "v3-fallback");
                
                // ABSOLUTE EMERGENCY FALLBACK: If still empty, return a static system account
                if (mappedActors.Count == 0)
                {
                    _logger.LogCritical("[GetSuggestions] TOTAL FAILURE - Returning emergency static account.");
                    mappedActors.Add(new ProfileView
                    {
                        Did = "did:local:system",
                        Handle = "system.bskyclone.site",
                        DisplayName = "BlueSky Clone System",
                        Description = "No discovery data could be fetched at this time. Please try again later.",
                        IndexedAt = DateTime.UtcNow.ToString("o"),
                        Viewer = new Lexicons.App.Bsky.Actor.Defs.ViewerState { Muted = false, BlockedBy = false }
                    });
                }

                _logger.LogInformation("[GetSuggestions] Final return count: {Count}", mappedActors.Count);

                return Ok(new
                {
                    actors = mappedActors,
                    cursor = (string?)null
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in getSuggestions XRPC");
                return Ok(new { actors = new List<object>(), cursor = (string?)null });
            }
        }

        [AllowAnonymous]
        [HttpGet("app.bsky.feed.getPostThread")]
        public async Task<IActionResult> GetPostThread([FromQuery] string uri, [FromQuery] int depth = 0, [FromQuery] int parentHeight = 0, [FromQuery] int take = 20)
        {
            try
            {
                var userIdStr = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                Guid? viewerId = Guid.TryParse(userIdStr, out var vid) ? vid : null;

                _logger.LogInformation("XRPC GetPostThread for {Uri}, depth={Depth}, parentHeight={ParentHeight}, take={Take}", uri, depth, parentHeight, take);

                var thread = await _postService.GetPostThreadAsync(uri, depth, parentHeight, viewerId, take);
                if (thread == null) return NotFound(new { error = "NotFound", message = "Thread not found" });

                return Ok(thread);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in getPostThread XRPC");
                return StatusCode(500, new { error = "InternalError", message = ex.Message });
            }
        }

        [Authorize]
        [HttpPost("com.atproto.repo.uploadBlob")]
        [DisableRequestSizeLimit]
        public async Task<IActionResult> UploadBlob()
        {
            try
            {
                var contentType = Request.ContentType ?? "application/octet-stream";
                var stream = Request.Body;

                var (relativePath, cid, _) = await _postService.SaveBlobAsync(stream, contentType, "blobs");
                
                var response = new UploadBlobResponse
                {
                    Blob = new BlobData
                    {
                        MimeType = contentType,
                        Size = Request.ContentLength ?? 0,
                        Ref = new BlobRef { Link = cid }
                    }
                };

                return Ok(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error uploading blob");
                return StatusCode(500, new { error = "InternalError" });
            }
        }

        [Authorize]
        [HttpGet("app.bsky.notification.listNotifications")]
        public async Task<IActionResult> ListNotifications([FromQuery] int limit = 50, [FromQuery] string? cursor = null)
        {
            try
            {
                var userIdStr = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId)) return Unauthorized();

                var notifications = await _notificationService.GetNotificationsAsync(userId, limit, cursor);

                var response = new ListNotificationsResponse
                {
                    Notifications = notifications.Notifications.Select(n => new NotificationView
                    {
                        Uri = n.Uri,
                        Cid = n.Cid,
                        Author = new ProfileViewBasic
                        {
                            Did = n.Sender?.Did ?? "",
                            Handle = n.Sender?.Handle ?? "unknown",
                            DisplayName = n.Sender?.DisplayName,
                            Avatar = n.Sender?.AvatarUrl,
                            Viewer = new BSkyClone.Lexicons.App.Bsky.Actor.Defs.ViewerState
                            {
                                Following = n.Sender?.FollowingReference,
                                FollowedBy = (n.Reason?.ToLowerInvariant() == "follow" || n.Sender?.IsFollowedBy == true) ? "followed" : null
                            }
                        },
                        Reason = n.Reason?.ToLowerInvariant() ?? "unknown",
                        ReasonSubject = n.ReasonSubject,
                        PostAuthorHandle = n.PostAuthorHandle,
                        PostId = n.PostId,
                        IsRead = n.IsRead,
                        IndexedAt = n.CreatedAt.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                        // Custom fields for list invitations
                        ListId = n.ListId,
                        InvitationStatus = n.InvitationStatus,
                        Title = n.Title,
                        Content = n.Content,
                        PostText = n.PostText,
                        PostImage = n.PostImage,
                        Record = new Dictionary<string, object>
                        {
                            { "$type", n.Reason?.ToLowerInvariant() == "follow" ? "app.bsky.graph.follow" : "app.bsky.notification.event" },
                            { "text", n.Content ?? "" },
                            { "createdAt", n.CreatedAt.ToString("yyyy-MM-ddTHH:mm:ss.fffZ") }
                        }
                    }).ToList(),
                    Cursor = notifications.Cursor
                };


                return Ok(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "XRPC ListNotifications error");
                return Ok(new ListNotificationsResponse { Notifications = new List<NotificationView>() });
            }
        }

        [AllowAnonymous]
        [HttpGet("app.bsky.graph.getLists")]
        public async Task<IActionResult> GetLists([FromQuery] string? actor = null, [FromQuery] int limit = 50, [FromQuery] string? cursor = null)
        {
            try
            {
                // Resolve actor if missing
                if (string.IsNullOrEmpty(actor))
                {
                    actor = User.FindFirst("did")?.Value ?? User.FindFirst("handle")?.Value ?? User.FindFirst("sub")?.Value;
                }

                if (string.IsNullOrEmpty(actor))
                {
                    return Ok(new { lists = new List<object>(), cursor = (string?)null });
                }

                // IMPORTANT: If actor is a local GUID, resolve it to a DID/Handle for the proxy
                if (Guid.TryParse(actor, out var actorGuid))
                {
                    var localUser = await _userService.GetUserByIdAsync(actorGuid);
                    if (localUser != null)
                    {
                        actor = localUser.Did ?? localUser.Handle;
                    }
                }


                // Host provided by user for feed: entoloma.us-west.host.bsky.network
                using var client = _httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(10);
                
                // Forward the Authorization header from the request
                if (Request.Headers.TryGetValue("Authorization", out var authHeader))
                {
                    client.DefaultRequestHeaders.Add("Authorization", authHeader.ToString());
                }

                var bskyUrl = $"https://public.api.bsky.app/xrpc/app.bsky.graph.getLists?actor={Uri.EscapeDataString(actor)}&limit={limit}";
                if (!string.IsNullOrEmpty(cursor)) bskyUrl += $"&cursor={Uri.EscapeDataString(cursor)}";
                
                var bskyResponse = await client.GetAsync(bskyUrl);
                if (bskyResponse.IsSuccessStatusCode)
                {
                    var content = await bskyResponse.Content.ReadAsStringAsync();
                    return Content(content, "application/json");
                }
                else
                {
                    var errorContent = await bskyResponse.Content.ReadAsStringAsync();
                    _logger.LogWarning("Bluesky Proxy getLists failed for {actor}: {status} {content}", actor, bskyResponse.StatusCode, errorContent);
                    return StatusCode((int)bskyResponse.StatusCode, errorContent);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "XRPC GetLists proxy error for actor {actor}", actor);
                return StatusCode(500, new { error = "ProxyError", message = ex.Message });
            }
        }



        [AllowAnonymous]
        [HttpGet("app.bsky.graph.getList")]
        public async Task<IActionResult> GetList([FromQuery] string list, [FromQuery] int limit = 50, [FromQuery] string? cursor = null)
        {
            try
            {
                // ALWAYS Proxy to real Bluesky AppView
                using var client = _httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(10);

                // Forward the Authorization header from the request
                if (Request.Headers.TryGetValue("Authorization", out var authHeader))
                {
                    client.DefaultRequestHeaders.Add("Authorization", authHeader.ToString());
                }

                // Use the specialized host provided by user if possible, fallback to public
                var bskyUrl = $"https://entoloma.us-west.host.bsky.network/xrpc/app.bsky.graph.getList?list={Uri.EscapeDataString(list)}&limit={limit}";
                if (!string.IsNullOrEmpty(cursor)) bskyUrl += $"&cursor={Uri.EscapeDataString(cursor)}";
                
                var bskyResponse = await client.GetAsync(bskyUrl);
                if (!bskyResponse.IsSuccessStatusCode)
                {
                    // Fallback to public API if specialized host fails (e.g. 404/401)
                    bskyUrl = $"https://public.api.bsky.app/xrpc/app.bsky.graph.getList?list={Uri.EscapeDataString(list)}&limit={limit}";
                    if (!string.IsNullOrEmpty(cursor)) bskyUrl += $"&cursor={Uri.EscapeDataString(cursor)}";
                    bskyResponse = await client.GetAsync(bskyUrl);
                }

                if (bskyResponse.IsSuccessStatusCode)
                {
                    var content = await bskyResponse.Content.ReadAsStringAsync();
                    return Content(content, "application/json");
                }
                else
                {
                    var errorContent = await bskyResponse.Content.ReadAsStringAsync();
                    _logger.LogWarning("Bluesky Proxy getList failed for {list}: {status} {content}", list, bskyResponse.StatusCode, errorContent);
                    return StatusCode((int)bskyResponse.StatusCode, errorContent);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "XRPC GetList proxy error for {list}", list);
                return StatusCode(500, new { error = "ProxyError", message = ex.Message });
            }
        }

        [AllowAnonymous]
        [HttpGet("app.bsky.feed.getListFeed")]
        public async Task<IActionResult> GetListFeed([FromQuery] string list, [FromQuery] int limit = 50, [FromQuery] string? cursor = null)
        {
            try
            {
                // ALWAYS Proxy to real Bluesky AppView
                // Host provided by user: entoloma.us-west.host.bsky.network
                using var client = _httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(10);

                // Forward the Authorization header from the request
                if (Request.Headers.TryGetValue("Authorization", out var authHeader))
                {
                    client.DefaultRequestHeaders.Add("Authorization", authHeader.ToString());
                }

                var bskyUrl = $"https://entoloma.us-west.host.bsky.network/xrpc/app.bsky.feed.getListFeed?list={Uri.EscapeDataString(list)}&limit={limit}";
                if (!string.IsNullOrEmpty(cursor)) bskyUrl += $"&cursor={Uri.EscapeDataString(cursor)}";

                var bskyResponse = await client.GetAsync(bskyUrl);
                if (!bskyResponse.IsSuccessStatusCode)
                {
                    // Fallback to public API
                    bskyUrl = $"https://public.api.bsky.app/xrpc/app.bsky.feed.getListFeed?list={Uri.EscapeDataString(list)}&limit={limit}";
                    if (!string.IsNullOrEmpty(cursor)) bskyUrl += $"&cursor={Uri.EscapeDataString(cursor)}";
                    bskyResponse = await client.GetAsync(bskyUrl);
                }

                if (bskyResponse.IsSuccessStatusCode)
                {
                    var content = await bskyResponse.Content.ReadAsStringAsync();
                    return Content(content, "application/json");
                }
                else
                {
                    var errorContent = await bskyResponse.Content.ReadAsStringAsync();
                    _logger.LogWarning("Bluesky Proxy getListFeed failed for {list}: {status} {content}", list, bskyResponse.StatusCode, errorContent);
                    return StatusCode((int)bskyResponse.StatusCode, errorContent);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "XRPC GetListFeed proxy error for {list}", list);
                return StatusCode(500, new { error = "ProxyError", message = ex.Message });
            }
        }

        [AllowAnonymous]
        [HttpGet("app.bsky.graph.getListMembers")]
        public async Task<IActionResult> GetListMembers([FromQuery] string list, [FromQuery] int limit = 50, [FromQuery] string? cursor = null)
        {
            try
            {
                // ALWAYS Proxy to real Bluesky AppView
                using var client = _httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(10);
                var bskyUrl = $"https://public.api.bsky.app/xrpc/app.bsky.graph.getListMembers?list={Uri.EscapeDataString(list)}&limit={limit}";
                if (!string.IsNullOrEmpty(cursor)) bskyUrl += $"&cursor={Uri.EscapeDataString(cursor)}";
                
                var bskyResponse = await client.GetAsync(bskyUrl);
                if (bskyResponse.IsSuccessStatusCode)
                {
                    var content = await bskyResponse.Content.ReadAsStringAsync();
                    return Content(content, "application/json");
                }
                else
                {
                    var errorContent = await bskyResponse.Content.ReadAsStringAsync();
                    return StatusCode((int)bskyResponse.StatusCode, errorContent);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "XRPC GetListMembers proxy error for {list}", list);
                return StatusCode(500, new { error = "ProxyError", message = ex.Message });
            }
        }


        [Authorize]
        [HttpGet("app.bsky.notification.getUnreadCount")]
        public async Task<IActionResult> GetUnreadCount()
        {
            var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
            if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                return Unauthorized();

            var count = await _notificationService.GetUnreadCountAsync(userId);

            return Ok(new Lexicons.App.Bsky.Notification.GetUnreadCountResponse
            {
                Count = count
            });
        }

        [Authorize]
        [HttpPost("com.atproto.moderation.createReport")]
        public async Task<IActionResult> CreateReport([FromBody] Lexicons.Com.Atproto.Moderation.CreateReportRequest request)
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                    return Unauthorized();

                var user = await _userService.GetUserByIdAsync(userId);
                if (user == null) return Unauthorized();

                var subjectUri = request.Subject.Uri ?? request.Subject.Did ?? "";
                var subjectType = request.Subject.Type;

                var report = await _labelingService.CreateReportAsync(
                    userId,
                    subjectType,
                    subjectUri,
                    request.ReasonType,
                    request.Reason,
                    request.Subject.Cid
                );

                // Also forward report to Bluesky Moderation Service (Ozone) when user has a remote DID
                if (!string.IsNullOrEmpty(user.Did) && !user.Did.StartsWith("did:local:", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId);
                        if (!string.IsNullOrWhiteSpace(token))
                        {
                            await _xrpcProxy.ProxyRequestAsync(
                                user.Did,
                                "com.atproto.moderation.createReport",
                                new Dictionary<string, string?>(),
                                token,
                                "POST",
                                new
                                {
                                    reasonType = request.ReasonType,
                                    reason = request.Reason ?? "",
                                    subject = new Dictionary<string, object?>
                                    {
                                        ["$type"] = request.Subject.Type.Contains("repoRef", StringComparison.OrdinalIgnoreCase)
                                            ? "com.atproto.admin.defs#repoRef"
                                            : "com.atproto.repo.strongRef",
                                        ["did"] = request.Subject.Type.Contains("repoRef", StringComparison.OrdinalIgnoreCase)
                                            ? (request.Subject.Did ?? subjectUri)
                                            : null,
                                        ["uri"] = request.Subject.Type.Contains("repoRef", StringComparison.OrdinalIgnoreCase)
                                            ? null
                                            : subjectUri,
                                        ["cid"] = request.Subject.Type.Contains("repoRef", StringComparison.OrdinalIgnoreCase)
                                            ? null
                                            : request.Subject.Cid
                                    }
                                },
                                userId);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Remote Bluesky createReport forwarding failed (local report saved).");
                    }
                }

                return Ok(new Lexicons.Com.Atproto.Moderation.CreateReportResponse
                {
                    Id = report.Id.GetHashCode(), // Mocking a long ID for lexicon compliance
                    ReasonType = report.ReasonType,
                    Subject = request.Subject,
                    Reporter = user.Did ?? user.Handle,
                    CreatedAt = report.CreatedAt.ToString("o")
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in createReport XRPC");
                return StatusCode(500, new { error = "InternalError" });
            }
        }

        [AllowAnonymous]
        [HttpGet("com.atproto.label.queryLabels")]
        public async Task<IActionResult> QueryLabels([FromQuery] string[] uriPatterns, [FromQuery] string[]? sources = null, [FromQuery] int limit = 50, [FromQuery] string? cursor = null)
        {
            try
            {
                // AT Protocol queryLabels usually searches by URI patterns
                // For simplicity, we'll support exact URI matches from uriPatterns
                var labels = await _labelingService.GetLabelsForSubjectsAsync(uriPatterns);
                
                var response = new Lexicons.Com.Atproto.Label.QueryLabelsResponse
                {
                    Labels = labels.Select(l => new Lexicons.Com.Atproto.Label.LabelView
                    {
                        Src = l.Src,
                        Uri = l.Uri,
                        Cid = l.Cid,
                        Val = l.Val,
                        Neg = l.Neg,
                        Cts = l.CreatedAt.ToString("o")
                    }).ToList(),
                    Cursor = null
                };

                return Ok(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in queryLabels XRPC");
                return StatusCode(500, new { error = "InternalError" });
            }
        }

        [AllowAnonymous]
        [HttpGet("com.atproto.label.getLabelDefinitions")]
        public IActionResult GetLabelDefinitions()
        {
            var response = new Lexicons.Com.Atproto.Label.GetLabelDefinitionsResponse
            {
                Definitions = new List<Lexicons.Com.Atproto.Label.LabelDefinition>
                {
                    new() { 
                        Identifier = "spam", 
                        Severity = "inform", 
                        Blurs = "none", 
                        DefaultSetting = "warn",
                        Locales = new List<Lexicons.Com.Atproto.Label.LabelLocale> { new() { Name = "Spam", Description = "Unwanted commercial content" } }
                    },
                    new() { 
                        Identifier = "harassment", 
                        Severity = "alert", 
                        Blurs = "content", 
                        DefaultSetting = "hide",
                        Locales = new List<Lexicons.Com.Atproto.Label.LabelLocale> { new() { Name = "Harassment", Description = "Offensive or insulting behavior" } }
                    }
                }
            };
            return Ok(response);
        }

        [Authorize]
        [HttpPost("app.bsky.notification.updateSeen")]
        public async Task<IActionResult> UpdateSeen([FromBody] Lexicons.App.Bsky.Notification.UpdateSeenRequest request)
        {
            var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
            if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                return Unauthorized();

            await _notificationService.MarkAllAsReadAsync(userId);
            return Ok();
        }

        [Authorize]
        [HttpGet("app.bsky.notification.getPreferences")]
        public async Task<IActionResult> GetNotificationPreferences(CancellationToken ct = default)
        {
            var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
            if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                return Unauthorized();

            var settings = await _userService.SyncSettingsFromAtProtoAsync(userId, null, ct);
            var dto = UserSettingDto.FromModel(settings);
            if (dto.NotificationPreferences.HasValue)
            {
                return Ok(new { preferences = dto.NotificationPreferences.Value });
            }
            return Ok(new { preferences = new { } });
        }

        [Authorize]
        [HttpPost("app.bsky.notification.putPreferencesV2")]
        public async Task<IActionResult> PutNotificationPreferencesV2([FromBody] JsonElement request)
        {
            var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
            if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                return Unauthorized();

            var updated = await _userService.UpdateSettingsAsync(userId, new UserSettingDto(NotificationPreferences: request));
            var dto = UserSettingDto.FromModel(updated);
            return Ok(new { preferences = dto.NotificationPreferences });
        }

        [AllowAnonymous]
        [HttpGet("app.bsky.actor.getProfile")]
        public async Task<IActionResult> GetProfile([FromQuery] string actor)
        {
            try
            {
                var viewerIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                Guid? viewerId = Guid.TryParse(viewerIdStr, out var vid) ? vid : null;

                User? user = null;
                if (Guid.TryParse(actor, out var id))
                    user = await _userService.GetUserByIdAsync(id);
                else if (actor.StartsWith("did:"))
                    user = await _userService.GetUserByDidAsync(actor);
                else
                    user = await _userService.GetUserByHandleAsync(actor);

                if (user == null && !string.IsNullOrEmpty(actor))
                {
                    // Try to resolve remote profile if not found locally
                    (user, _) = await _userService.ResolveRemoteProfileAsync(actor);
                }

                if (user == null) return NotFound(new { error = "AccountNotFound", message = "Account not found" });
                
                // Fetch the detailed profile
                var profile = await MapUserToProfileViewDetailed(user, viewerId);

                // Refresh remote profile stats if it's a non-local user
                if (!string.IsNullOrEmpty(user.Did) && !user.Did.EndsWith(":local"))
                {
                    try
                    {
                        var (resolved, _) = await _userService.ResolveRemoteProfileAsync(user.Did);
                        if (resolved != null) user = resolved;
                    }
                    catch { /* Best effort */ }
                }

                // Trust the incrementally maintained counters for both local and remote users.
                int followersCount = user.FollowersCount ?? 0;
                int followsCount = user.FollowingCount ?? 0;
                int postsCount = user.PostsCount ?? 0;

                // Populate the results into the profile object we created earlier
                profile.FollowersCount = followersCount;
                profile.FollowsCount = followsCount;
                profile.PostsCount = postsCount;
                profile.Viewer = new Lexicons.App.Bsky.Actor.Defs.ViewerState
                {
                    Muted = viewerId.HasValue && await _userService.IsMutedAsync(viewerId.Value, user.Id),
                    BlockedBy = viewerId.HasValue && await _userService.IsBlockedByAsync(viewerId.Value, user.Id),
                    Blocking = viewerId.HasValue ? (await _userService.IsBlockedAsync(viewerId.Value, user.Id) ? $"at://{user.Did}/app.bsky.graph.block/self" : null) : null,
                    Following = viewerId.HasValue ? (await _userService.IsFollowingAsync(viewerId.Value, user.Id) ? $"at://{user.Did}/app.bsky.graph.follow/self" : null) : null
                };

                return Ok(profile);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in getProfile XRPC");
                return StatusCode(500, new { error = "InternalError" });
            }
        }

        [AllowAnonymous]
        [HttpGet("app.bsky.actor.getProfiles")]
        public async Task<IActionResult> GetProfiles([FromQuery] string[] actors)
        {
            try
            {
                var viewerIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                Guid? viewerId = Guid.TryParse(viewerIdStr, out var vid) ? vid : null;

                if (actors == null || actors.Length == 0)
                {
                    return Ok(new { profiles = new List<object>() });
                }

                var users = await _userService.GetProfilesAsync(actors, viewerId);
                var profiles = new List<ProfileViewDetailed>();

                foreach (var user in users)
                {
                    var profile = await MapUserToProfileViewDetailed(user, viewerId);
                    
                    // Refresh stats for non-local
                    int followersCount = user.FollowersCount ?? 0;
                    int followsCount = user.FollowingCount ?? 0;
                    int pc = user.PostsCount ?? 0;

                    profile.FollowersCount = followersCount;
                    profile.FollowsCount = followsCount;
                    profile.PostsCount = pc;

                    profiles.Add(profile);
                }

                return Ok(new { profiles });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in getProfiles XRPC");
                return StatusCode(500, new { error = "InternalError" });
            }
        }

        [AllowAnonymous]
        [HttpGet("app.bsky.feed.getAuthorFeed")]
        public async Task<IActionResult> GetAuthorFeed(
            [FromQuery] string actor,
            [FromQuery] int limit = 50,
            [FromQuery] string? cursor = null,
            [FromQuery] string? filter = null,
            [FromQuery] bool includePins = false)
        {
            try
            {
                var viewerIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                Guid? viewerId = Guid.TryParse(viewerIdStr, out var vid) ? vid : null;

                User? user = null;
                if (Guid.TryParse(actor, out var id))
                    user = await _userService.GetUserByIdAsync(id);
                else if (actor.StartsWith("did:"))
                    user = await _userService.GetUserByDidAsync(actor);
                else
                    user = await _userService.GetUserByHandleAsync(actor);

                if (user == null && !string.IsNullOrEmpty(actor))
                {
                    // Try to resolve remote profile if not found locally
                    (user, _) = await _userService.ResolveRemoteProfileAsync(actor);
                }

                if (user == null) return NotFound(new { error = "AccountNotFound", message = "Account not found" });

                int skip = 0;
                if (!string.IsNullOrEmpty(cursor) && int.TryParse(cursor, out var skipVal)) skip = skipVal;

                var posts = await _postService.GetUserPostsAsync(actor ?? user.Did ?? user.Handle, viewerId, skip, limit, filter, cursor, false, includePins);
                
                var feed = posts.Posts.Select(p => new Lexicons.App.Bsky.Feed.FeedViewPost
                {
                    Post = new Lexicons.App.Bsky.Feed.PostView
                    {
                        Uri = $"at://{p.Author?.Did ?? "unknown"}/app.bsky.feed.post/{p.Tid}",
                        Cid = p.Cid ?? p.Id.ToString(),
                        Author = new Lexicons.App.Bsky.Actor.Defs.ProfileViewBasic
                        {
                            Did = p.Author?.Did ?? "",
                            Handle = p.Author?.Handle ?? "unknown",
                            DisplayName = p.Author?.DisplayName,
                            Avatar = p.Author?.AvatarUrl,
                        },
                        Record = new Dictionary<string, object>
                        {
                            { "text", p.Content ?? "" },
                            { "createdAt", p.CreatedAt?.ToString("o") ?? "" },
                            { "$type", "app.bsky.feed.post" }
                        },
                        ReplyCount = p.RepliesCount,
                        RepostCount = p.RepostsCount,
                        LikeCount = p.LikesCount,
                        IndexedAt = p.CreatedAt?.ToString("o") ?? DateTime.UtcNow.ToString("o"),
                        Viewer = new Lexicons.App.Bsky.Feed.ViewerState
                        {
                            Like = p.Viewer?.Like,
                            Repost = p.Viewer?.Repost
                        }
                    },
                    Reason = p.IsPinned ? new { @type = "app.bsky.feed.defs#reasonPin" } : 
                             (p.RepostedBy != null ? new { 
                                 @type = "app.bsky.feed.defs#reasonRepost",
                                 by = new {
                                     did = p.RepostedBy.Did,
                                     handle = p.RepostedBy.Handle,
                                     displayName = p.RepostedBy.DisplayName,
                                     avatar = p.RepostedBy.AvatarUrl,
                                     indexedAt = DateTime.UtcNow.ToString("o")
                                 },
                                 indexedAt = DateTime.UtcNow.ToString("o")
                             } : null)
                }).ToList();

                return Ok(new Lexicons.App.Bsky.Feed.GetAuthorFeedResponse
                {
                    Feed = feed,
                    Cursor = posts.Cursor ?? (skip + limit).ToString()
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in getAuthorFeed XRPC");
                return StatusCode(500, new { error = "InternalError" });
            }
        }

        [AllowAnonymous]
        [HttpGet("app.bsky.feed.getAuthorFeed/stream")]
        public async Task GetAuthorFeedStream(
            [FromQuery] string actor,
            [FromQuery] int limit = 50,
            [FromQuery] string? cursor = null,
            [FromQuery] string? filter = null,
            [FromQuery] bool includePins = false)
        {
            Response.ContentType = "application/x-ndjson";
            Response.Headers["Cache-Control"] = "no-cache";
            Response.Headers["Connection"] = "keep-alive";
            Response.Headers["X-Content-Type-Options"] = "nosniff";

            try
            {
                var viewerIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                Guid? viewerId = Guid.TryParse(viewerIdStr, out var vid) ? vid : null;

                // Yield individual posts to the stream
                var options = new System.Text.Json.JsonSerializerOptions 
                { 
                    PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
                };

                await foreach (var p in _postService.GetUserPostsStreamAsync(actor, viewerId, limit, filter, cursor, includePins))
                {
                    var json = System.Text.Json.JsonSerializer.Serialize(p, options);
                    await Response.Body.WriteAsync(System.Text.Encoding.UTF8.GetBytes(json + "\n"));
                    await Response.Body.FlushAsync();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in getAuthorFeed stream for actor {Actor}", actor);
            }
        }

        [Authorize]
        [HttpPost("com.atproto.repo.deleteRecord")]
        public async Task<IActionResult> DeleteRecord([FromBody] DeleteRecordRequest request)
        {
            try
            {
                var userDid = User.FindFirst("did")?.Value;
                var userHandle = User.FindFirst("handle")?.Value;
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;

                bool isAuthorizedRepo = (!string.IsNullOrEmpty(userDid) && request.Repo == userDid) || 
                                        (!string.IsNullOrEmpty(userHandle) && request.Repo == userHandle) || 
                                        (!string.IsNullOrEmpty(userIdStr) && request.Repo == userIdStr);

                if (string.IsNullOrEmpty(userIdStr) || !isAuthorizedRepo)
                {
                    return Unauthorized(new { error = "InvalidRepo", message = "You can only delete records in your own repo" });
                }

                if (!Guid.TryParse(userIdStr, out var userId))
                    return Unauthorized(new { error = "AuthFailed" });

                // Synchronize with SQL Application Layer
                if (request.Collection == "app.bsky.feed.post")
                {
                    var post = await _postService.GetPostByTidAsync(request.Rkey);
                    if (post != null)
                    {
                        // DeletePostAsync handles both SQL and Repo deletion
                        await _postService.DeletePostAsync(userId, post.Id);
                    }
                    else
                    {
                        // If not in SQL, ensure it's removed from Repo at least
                        await _repoManager.DeleteRecordAsync(userDid ?? userHandle ?? userIdStr!, request.Collection, request.Rkey);
                    }
                }
                else if (request.Collection == "app.bsky.graph.list")
                {
                    var uri = $"at://{userDid ?? userIdStr!}/app.bsky.graph.list/{request.Rkey}";
                    var list = await _unitOfWork.Lists.Query().FirstOrDefaultAsync(l => l.Uri == uri);
                    if (list != null)
                    {
                        list.IsDeleted = true;
                        _unitOfWork.Lists.Update(list);
                        await _unitOfWork.CompleteAsync();
                    }
                    await _repoManager.DeleteRecordAsync(userDid ?? userHandle ?? userIdStr!, request.Collection, request.Rkey);
                }
                else if (request.Collection == "app.bsky.graph.listitem")
                {
                    var uri = $"at://{userDid ?? userIdStr!}/app.bsky.graph.listitem/{request.Rkey}";
                    var member = await _unitOfWork.ListMembers.Query().FirstOrDefaultAsync(lm => lm.Uri == uri);
                    if (member != null)
                    {
                        _unitOfWork.ListMembers.Remove(member);
                        await _unitOfWork.CompleteAsync();
                    }
                    await _repoManager.DeleteRecordAsync(userDid ?? userHandle ?? userIdStr!, request.Collection, request.Rkey);
                }
                else
                {
                    // Generic repo deletion
                    await _repoManager.DeleteRecordAsync(userDid ?? userHandle ?? userIdStr!, request.Collection, request.Rkey);
                    
                    // TODO: Handle specialized SQL deletion for Likes, Follows if needed
                }

                return Ok();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in deleteRecord XRPC");
                return StatusCode(500, new { error = "InternalError", message = ex.Message });
            }
        }

        [Authorize]
        [HttpPost("com.atproto.repo.putRecord")]
        public async Task<IActionResult> PutRecord([FromBody] PutRecordRequest request)
        {
            try
            {
                var userDid = User.FindFirst("did")?.Value;
                var userHandle = User.FindFirst("handle")?.Value;
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;

                bool isAuthorizedRepo = (!string.IsNullOrEmpty(userDid) && request.Repo == userDid) || 
                                        (!string.IsNullOrEmpty(userHandle) && request.Repo == userHandle) || 
                                        (!string.IsNullOrEmpty(userIdStr) && request.Repo == userIdStr);

                if (string.IsNullOrEmpty(userIdStr) || !isAuthorizedRepo)
                {
                    return Unauthorized(new { error = "InvalidRepo", message = "You can only put records in your own repo" });
                }

                // putRecord is "Update or Create". RepoManager.CreateRecordAsync with rkey handles this in the MST.
                var cid = await _repoManager.CreateRecordAsync(userDid ?? userHandle ?? userIdStr!, request.Collection, request.Record, request.Rkey);

                // TODO: For app.bsky.feed.post, synchronize with SQL (Update existing or Create new)
                // For now, we support CreateRecord as the primary way of posting.

                return Ok(new PutRecordResponse
                {
                    Uri = $"at://{userDid ?? userIdStr!}/{request.Collection}/{request.Rkey}",
                    Cid = cid
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in putRecord XRPC");
                return StatusCode(500, new { error = "InternalError", message = ex.Message });
            }
        }

        [AllowAnonymous]
        [HttpGet("app.bsky.graph.getFollowers")]
        public async Task<IActionResult> GetFollowersXRPC([FromQuery] string actor, [FromQuery] int limit = 50, [FromQuery] string? cursor = null)
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                Guid? viewerId = Guid.TryParse(userIdStr, out var vId) ? vId : null;

                var cacheKey = $"xrpc_getfollowers_{actor}_{limit}_{cursor ?? "root"}_{viewerId?.ToString() ?? "anon"}";
                var cachedJson = await _cache.GetStringAsync(cacheKey);
                if (!string.IsNullOrEmpty(cachedJson))
                {
                    return Content(cachedJson, "application/json");
                }

                var (users, nextCursor) = await _userService.GetFollowersAsync(actor, limit, cursor, viewerId);
                
                // Fetch the subject profile
                User? subjectUser = null;
                if (Guid.TryParse(actor, out var id)) subjectUser = await _userService.GetUserByIdAsync(id);
                else if (actor.StartsWith("did:")) subjectUser = await _userService.GetUserByDidAsync(actor);
                else subjectUser = await _userService.GetUserByHandleAsync(actor);

                if (subjectUser == null) (subjectUser, _) = await _userService.ResolveRemoteProfileAsync(actor, viewerId: viewerId);
                if (subjectUser == null) return NotFound(new { error = "AccountNotFound" });

                var mappedFollowers = new List<ProfileView>();
                foreach (var u in users)
                {
                    try
                    {
                        mappedFollowers.Add(await MapUserToProfileView(u, viewerId));
                    }
                    catch (Exception mapEx)
                    {
                        _logger.LogError(mapEx, "Error mapping follower user {UserId} to ProfileView", u.Id);
                    }
                }

                var response = new GetFollowersResponse
                {
                    Subject = await MapUserToProfileViewDetailed(subjectUser, viewerId, resolveRemotePinnedPost: false),
                    Followers = mappedFollowers,
                    Cursor = nextCursor
                };

                var json = JsonSerializer.Serialize(response);
                await _cache.SetStringAsync(cacheKey, json, new DistributedCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5)
                });

                return Content(json, "application/json");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "XRPC GetFollowers error");
                return StatusCode(500, new { error = "InternalError" });
            }
        }

        [AllowAnonymous]
        [HttpGet("app.bsky.graph.getFollows")]
        public async Task<IActionResult> GetFollowsXRPC([FromQuery] string actor, [FromQuery] int limit = 50, [FromQuery] string? cursor = null)
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                Guid? viewerId = Guid.TryParse(userIdStr, out var vId) ? vId : null;

                var cacheKey = $"xrpc_getfollows_{actor}_{limit}_{cursor ?? "root"}_{viewerId?.ToString() ?? "anon"}";
                var cachedJson = await _cache.GetStringAsync(cacheKey);
                if (!string.IsNullOrEmpty(cachedJson))
                {
                    return Content(cachedJson, "application/json");
                }

                _logger.LogInformation("GetFollows XRPC called for actor: {Actor}, limit: {Limit}, cursor: {Cursor}", actor, limit, cursor);
                
                var (users, nextCursor) = await _userService.GetFollowingAsync(actor, limit, cursor, viewerId);
                
                _logger.LogInformation("GetFollowingAsync returned {Count} users", users.Count);
                
                // Fetch the subject profile
                User? subjectUser = null;
                if (Guid.TryParse(actor, out var id)) subjectUser = await _userService.GetUserByIdAsync(id);
                else if (actor.StartsWith("did:")) subjectUser = await _userService.GetUserByDidAsync(actor);
                else subjectUser = await _userService.GetUserByHandleAsync(actor);

                if (subjectUser == null) (subjectUser, _) = await _userService.ResolveRemoteProfileAsync(actor, viewerId: viewerId);
                if (subjectUser == null)
                {
                    _logger.LogWarning("Subject user not found for actor: {Actor}", actor);
                    return NotFound(new { error = "AccountNotFound" });
                }

                var mappedFollows = new List<ProfileView>();
                foreach (var u in users)
                {
                    try
                    {
                        mappedFollows.Add(await MapUserToProfileView(u, viewerId));
                    }
                    catch (Exception mapEx)
                    {
                        _logger.LogError(mapEx, "Error mapping user {UserId} to ProfileView", u.Id);
                    }
                }

                var response = new GetFollowsResponse
                {
                    Subject = await MapUserToProfileViewDetailed(subjectUser, viewerId, resolveRemotePinnedPost: false),
                    Follows = mappedFollows,
                    Cursor = nextCursor
                };

                var json = JsonSerializer.Serialize(response);
                await _cache.SetStringAsync(cacheKey, json, new DistributedCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5)
                });

                return Content(json, "application/json");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "XRPC GetFollows error for actor: {Actor}", actor);
                return StatusCode(500, new { error = "InternalError", message = ex.Message });
            }
        }

        [Authorize]
        [HttpGet("app.bsky.graph.getMutes")]
        public async Task<IActionResult> GetMutesXRPC([FromQuery] int limit = 50, [FromQuery] string? cursor = null)
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                    return Unauthorized();

                var (users, nextCursor) = await _userService.GetMutedUsersAsync(userId, limit, cursor);
                
                var mappedMutes = new List<ProfileView>();
                foreach (var u in users)
                {
                    mappedMutes.Add(await MapUserToProfileView(u, userId));
                }

                var response = new GetMutesResponse
                {
                    Mutes = mappedMutes,
                    Cursor = nextCursor
                };

                return Ok(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "XRPC GetMutes error");
                return StatusCode(500, new { error = "InternalError" });
            }
        }

        [Authorize]
        [HttpGet("app.bsky.graph.getBlocks")]
        public async Task<IActionResult> GetBlocksXRPC([FromQuery] int limit = 50, [FromQuery] string? cursor = null)
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                    return Unauthorized();

                var (users, nextCursor) = await _userService.GetBlockedUsersAsync(userId, limit, cursor);
                
                var mappedBlocks = new List<ProfileView>();
                foreach (var u in users)
                {
                    mappedBlocks.Add(await MapUserToProfileView(u, userId));
                }

                var response = new GetBlocksResponse
                {
                    Blocks = mappedBlocks,
                    Cursor = nextCursor
                };

                return Ok(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "XRPC GetBlocks error");
                return StatusCode(500, new { error = "InternalError" });
            }
        }

        [Authorize]
        [HttpPost("app.bsky.graph.muteThread")]
        public async Task<IActionResult> MuteThread([FromBody] BSkyClone.Lexicons.App.Bsky.Graph.MuteThreadRequest request)
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                    return Unauthorized();

                if (string.IsNullOrWhiteSpace(request?.Root))
                    return BadRequest(new { error = "InvalidRequest", message = "root is required" });

                var authorUser = await _unitOfWork.Users.GetByIdAsync(userId);
                if (authorUser != null && !string.IsNullOrEmpty(authorUser.Did))
                {
                    var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId);
                    if (!string.IsNullOrEmpty(token))
                    {
                        await _xrpcProxy.ProxyRequestAsync(authorUser.Did, "app.bsky.graph.muteThread", new Dictionary<string, string?>(), token, "POST", request);
                    }
                }

                await _cache.SetStringAsync($"thread_muted:{userId}:{request.Root}", "true", new DistributedCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(30)
                });

                return Ok(new { });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in muteThread XRPC");
                return StatusCode(500, new { error = "InternalError", message = ex.Message });
            }
        }

        [Authorize]
        [HttpPost("app.bsky.graph.unmuteThread")]
        public async Task<IActionResult> UnmuteThread([FromBody] BSkyClone.Lexicons.App.Bsky.Graph.MuteThreadRequest request)
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                    return Unauthorized();

                if (string.IsNullOrWhiteSpace(request?.Root))
                    return BadRequest(new { error = "InvalidRequest", message = "root is required" });

                var authorUser = await _unitOfWork.Users.GetByIdAsync(userId);
                if (authorUser != null && !string.IsNullOrEmpty(authorUser.Did))
                {
                    var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId);
                    if (!string.IsNullOrEmpty(token))
                    {
                        await _xrpcProxy.ProxyRequestAsync(authorUser.Did, "app.bsky.graph.unmuteThread", new Dictionary<string, string?>(), token, "POST", request);
                    }
                }

                await _cache.RemoveAsync($"thread_muted:{userId}:{request.Root}");

                return Ok(new { });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in unmuteThread XRPC");
                return StatusCode(500, new { error = "InternalError", message = ex.Message });
            }
        }

        [Authorize]
        [HttpPost("app.bsky.graph.muteActor")]
        public async Task<IActionResult> MuteActor([FromBody] BSkyClone.Lexicons.App.Bsky.Graph.MuteActorRequest request)
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                    return Unauthorized();

                if (string.IsNullOrWhiteSpace(request?.Actor))
                    return BadRequest(new { error = "InvalidRequest", message = "actor is required" });

                var targetUser = await _unitOfWork.Users.Query().FirstOrDefaultAsync(u => u.Did == request.Actor || u.Handle == request.Actor);
                if (targetUser != null)
                {
                    await _userService.MuteUserAsync(userId, targetUser.Id);
                }
                else
                {
                    var authorUser = await _unitOfWork.Users.GetByIdAsync(userId);
                    if (authorUser != null && !string.IsNullOrEmpty(authorUser.Did))
                    {
                        var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId);
                        if (!string.IsNullOrEmpty(token))
                        {
                            await _xrpcProxy.ProxyRequestAsync(authorUser.Did, "app.bsky.graph.muteActor", new Dictionary<string, string?>(), token, "POST", request);
                        }
                    }
                }

                return Ok(new { });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in muteActor XRPC");
                return StatusCode(500, new { error = "InternalError", message = ex.Message });
            }
        }

        [Authorize]
        [HttpPost("app.bsky.graph.unmuteActor")]
        public async Task<IActionResult> UnmuteActor([FromBody] BSkyClone.Lexicons.App.Bsky.Graph.MuteActorRequest request)
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                    return Unauthorized();

                if (string.IsNullOrWhiteSpace(request?.Actor))
                    return BadRequest(new { error = "InvalidRequest", message = "actor is required" });

                var targetUser = await _unitOfWork.Users.Query().FirstOrDefaultAsync(u => u.Did == request.Actor || u.Handle == request.Actor);
                if (targetUser != null)
                {
                    await _userService.UnmuteUserAsync(userId, targetUser.Id);
                }
                else
                {
                    var authorUser = await _unitOfWork.Users.GetByIdAsync(userId);
                    if (authorUser != null && !string.IsNullOrEmpty(authorUser.Did))
                    {
                        var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId);
                        if (!string.IsNullOrEmpty(token))
                        {
                            await _xrpcProxy.ProxyRequestAsync(authorUser.Did, "app.bsky.graph.unmuteActor", new Dictionary<string, string?>(), token, "POST", request);
                        }
                    }
                }

                return Ok(new { });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in unmuteActor XRPC");
                return StatusCode(500, new { error = "InternalError", message = ex.Message });
            }
        }

        private async Task<ProfileViewDetailed> MapUserToProfileViewDetailed(User user, Guid? viewerId = null, bool resolveRemotePinnedPost = true)
        {
            var profile = new ProfileViewDetailed
            {
                Did = user.Did ?? "",
                Handle = user.Handle ?? user.Did ?? "unknown",
                DisplayName = user.DisplayName,
                Description = user.Bio,
                Avatar = user.AvatarUrl,
                Banner = user.CoverImageUrl,
                FollowersCount = user.FollowersCount ?? 0,
                FollowsCount = user.FollowingCount ?? 0,
                PostsCount = user.PostsCount ?? 0,
                IndexedAt = user.CreatedAt?.ToString("o") ?? DateTime.UtcNow.ToString("o"),
                Viewer = new Lexicons.App.Bsky.Actor.Defs.ViewerState 
                { 
                    Muted = false, 
                    BlockedBy = false 
                }
            };

            if (viewerId.HasValue)
            {
                var follow = await _userService.GetFollowAsync(viewerId.Value, user.Id);
                profile.Viewer.Following = follow?.Uri;
                
                profile.Viewer.Muted = await _userService.IsMutedAsync(viewerId.Value, user.Id);
                profile.Viewer.BlockedBy = await _userService.IsBlockedByAsync(viewerId.Value, user.Id);
                
                var block = await _userService.GetBlockAsync(viewerId.Value, user.Id);
                profile.Viewer.Blocking = block?.Uri;
            }

            if (!string.IsNullOrEmpty(user.PinnedPostUri) && resolveRemotePinnedPost)
            {
                try
                {
                    var post = await _postService.GetPostByUriAsync(user.PinnedPostUri);
                    if (post != null)
                    {
                        var enrichedPosts = await _postService.EnrichAndFilterPostsAsync(new List<BSkyClone.DTOs.PostDto> { post }, viewerId ?? Guid.Empty);
                        if (enrichedPosts.Any())
                        {
                            profile.PinnedPost = enrichedPosts.First();
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to resolve pinned post {Uri} for user {Did}", user.PinnedPostUri, user.Did);
                }
            }

            return profile;
        }

        private async Task<ProfileView> MapUserToProfileView(User user, Guid? viewerId = null)
        {
            var avatar = user.AvatarUrl;
            if (!string.IsNullOrEmpty(avatar) && avatar.StartsWith("uploads/") && !avatar.StartsWith("/"))
            {
                avatar = "/" + avatar;
            }

            var view = new ProfileView
            {
                Did = user.Did ?? "",
                Handle = user.Handle ?? user.Did ?? "unknown",
                DisplayName = user.DisplayName,
                Description = user.Bio,
                Avatar = avatar,
                IndexedAt = user.CreatedAt?.ToString("o") ?? DateTime.UtcNow.ToString("o"),
                Viewer = new Lexicons.App.Bsky.Actor.Defs.ViewerState 
                { 
                    Muted = false, 
                    BlockedBy = false 
                }
            };

            if (viewerId.HasValue)
            {
                var follow = await _userService.GetFollowAsync(viewerId.Value, user.Id);
                view.Viewer.Following = follow?.Uri;
                
                view.Viewer.Muted = await _userService.IsMutedAsync(viewerId.Value, user.Id);
                view.Viewer.BlockedBy = await _userService.IsBlockedByAsync(viewerId.Value, user.Id);
                
                var block = await _userService.GetBlockAsync(viewerId.Value, user.Id);
                view.Viewer.Blocking = block?.Uri;
            }

            return view;
        }

        [HttpGet("{*lexicon}")]
        public IActionResult HandleLexiconGet(string lexicon)
        {
            _logger.LogWarning("Unhandled XRPC GET: {Lexicon}", lexicon);
            return BadRequest(new { error = "MethodNotImplemented", message = $"Lexicon {lexicon} is not yet implemented" });
        }

        [Authorize]
        [HttpGet("diag/feeds-debug")]
        public async Task<IActionResult> DiagFeedsDebug()
        {
            try
            {
                var userIdStr = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
                if (!Guid.TryParse(userIdStr, out var userId)) return Unauthorized();

                var user = await _userService.GetUserByIdAsync(userId);
                var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId);
                
                var diagnosticInfo = new Dictionary<string, object?>
                {
                    ["UserId"] = userId,
                    ["Handle"] = user?.Handle,
                    ["Did"] = user?.Did,
                    ["TokenAvailable"] = !string.IsNullOrEmpty(token),
                    ["TokenLength"] = token?.Length ?? 0,
                    ["HasRefreshTokenInDb"] = !string.IsNullOrEmpty(user?.BlueskyRefreshToken)
                };

                if (!string.IsNullOrEmpty(token) && user != null && !string.IsNullOrEmpty(user.Did))
                {
                    var prefResponse = await _userService.GetPreferencesRawAsync(user.Did, token);
                    
                    if (prefResponse.StatusCode == 401)
                    {
                        // Stale token in cache, force refresh and retry
                        token = await _userService.GetOrRefreshBlueskyTokenAsync(userId, forceRefresh: true);
                        if (!string.IsNullOrEmpty(token))
                        {
                            prefResponse = await _userService.GetPreferencesRawAsync(user.Did, token);
                            diagnosticInfo["TokenRefreshed"] = true;
                        }
                    }

                    diagnosticInfo["PrefStatus"] = prefResponse.StatusCode;
                    diagnosticInfo["PrefSuccess"] = prefResponse.Success;
                    diagnosticInfo["ResolvedPds"] = await _userService.GetResolvedPdsAsync(user.Did, forceRefresh: true);
                    
                    if (prefResponse.Success && !string.IsNullOrEmpty(prefResponse.Content))
                    {
                        diagnosticInfo["HasPreferences"] = true;
                        var feeds = await _feedService.GetUserFeedsAsync(userId, forceRefresh: true);
                        diagnosticInfo["FeedCount"] = feeds.Count();
                        diagnosticInfo["PinnedCount"] = feeds.Count(f => f.IsPinned);
                        diagnosticInfo["SavedUris"] = feeds.Select(f => f.Uri).ToList();
                        diagnosticInfo["PinnedUris"] = feeds.Where(f => f.IsPinned).Select(f => f.Uri).ToList();
                        
                        using var doc = JsonDocument.Parse(prefResponse.Content);
                        diagnosticInfo["RawPreferences"] = doc.RootElement.Clone();
                    }
                }

                return Ok(diagnosticInfo);
            }
            catch (Exception ex)
            {
                return Ok(new { error = ex.Message, stack = ex.StackTrace });
            }
        }
    }

    public class GetMutesResponse
    {
        public List<ProfileView> Mutes { get; set; } = new();
        public string? Cursor { get; set; }
    }

    public class GetBlocksResponse
    {
        public List<ProfileView> Blocks { get; set; } = new();
        public string? Cursor { get; set; }
    }
}
