using BSkyClone.DTOs;
using BSkyClone.Models;
using BSkyClone.UnitOfWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BSkyClone.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace BSkyClone.Services;

public interface IAuthService
{
    Task RequestPhoneVerificationAsync(string phone);
    Task<AuthResponse?> RegisterAsync(RegisterRequest request);
    Task<AuthResponse?> LoginAsync(LoginRequest request);
    Task<AuthResponse?> RefreshTokenAsync(string refreshToken);
    Task<AuthResponse?> GetUserProfileAsync(Guid userId, System.Threading.CancellationToken ct = default);
    Task<HandshakeResponse?> GetUserHandshakeAsync(Guid userId, System.Threading.CancellationToken ct = default);
    Task LogoutAsync(string refreshToken);
}

public class AuthService : IAuthService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IConfiguration _configuration;
    private readonly IDistributedCache _cache;
    private readonly IXrpcProxyService _xrpcProxy;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHubContext<PostHub> _postHubContext;
    private readonly ILogger<AuthService> _logger;
    private readonly IAccessLogService _accessLogService;

    public AuthService(IUnitOfWork unitOfWork, IConfiguration configuration, IDistributedCache cache, IXrpcProxyService xrpcProxy, IServiceScopeFactory scopeFactory, IHubContext<PostHub> postHubContext, ILogger<AuthService> logger, IAccessLogService accessLogService)
    {
        _unitOfWork = unitOfWork;
        _configuration = configuration;
        _cache = cache;
        _xrpcProxy = xrpcProxy;
        _scopeFactory = scopeFactory;
        _postHubContext = postHubContext;
        _logger = logger;
        _accessLogService = accessLogService;
    }

    public async Task RequestPhoneVerificationAsync(string phone)
    {
        using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new {
            phoneNumber = phone
        }), Encoding.UTF8, "application/json");

        var response = await httpClient.PostAsync("https://bsky.social/xrpc/com.atproto.server.requestPhoneVerification", content);
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync();
            throw new Exception($"Failed to request SMS Verification: {errorBody}");
        }
    }

    public async Task<AuthResponse?> RegisterAsync(RegisterRequest request)
    {
        var username = request.Username.ToLower();
        if (string.IsNullOrWhiteSpace(username) || 
            username.Length > 16 || 
            !Regex.IsMatch(username, @"^[a-z0-9.]+$"))
        {
            return null;
        }

        var handle = $"{username}.{request.HostingProvider.ToLower()}";

        // Proxy to Bluesky createAccount
        using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var payload = new Dictionary<string, object>
        {
            { "handle", handle },
            { "email", request.Email },
            { "password", request.Password }
        };

        if (!string.IsNullOrEmpty(request.VerificationPhone))
            payload["verificationPhone"] = request.VerificationPhone;
        
        if (!string.IsNullOrEmpty(request.VerificationCode))
            payload["verificationCode"] = request.VerificationCode;

        var content = new StringContent(System.Text.Json.JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        var response = await httpClient.PostAsync("https://bsky.social/xrpc/com.atproto.server.createAccount", content);
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync();
            throw new Exception(ParseBlueskyError("Bluesky Registration Failed", errorBody));
        }

        var bskySession = await System.Text.Json.JsonSerializer.DeserializeAsync<System.Text.Json.JsonElement>(await response.Content.ReadAsStreamAsync());
        
        string did = bskySession.GetProperty("did").GetString()!;
        string accessJwt = bskySession.GetProperty("accessJwt").GetString()!;
        string refreshJwt = bskySession.GetProperty("refreshJwt").GetString()!;

        var userId = Guid.NewGuid();
        var user = new User
        {
            Id = userId,
            Email = request.Email,
            Username = username,
            Handle = handle,
            DisplayName = request.DisplayName ?? username,
            Did = did,
            CreatedAt = DateTime.UtcNow,
            FollowersCount = 0,
            FollowingCount = 0,
            PostsCount = 0,
            PasswordHash = "PROXY_ACCOUNT", // No local password
            Salt = "PROXY_ACCOUNT",
            BlueskyAccessToken = accessJwt,
            BlueskyRefreshToken = refreshJwt,
            EmailConfirmed = bskySession.TryGetProperty("emailConfirmed", out var ec) && ec.GetBoolean()
        };

        user.UserSetting = new UserSetting
        {
            UserId = userId,
            AppLanguage = "en",
            ThemeMode = "system",
            FontSize = 15
        };

        await _unitOfWork.Users.AddAsync(user);
        await _unitOfWork.CompleteAsync();
        
        var token = GenerateJwtToken(user);
        var refreshToken = await GenerateAndSaveRefreshToken(user.Id);

        var bskyAccessCacheOptions = new DistributedCacheEntryOptions { 
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(110) 
        };
        var bskyRefreshCacheOptions = new DistributedCacheEntryOptions { 
            AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(30) 
        };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _cache.SetStringAsync($"BlueskyToken_{user.Id}", accessJwt, bskyAccessCacheOptions, cts.Token);
        await _cache.SetStringAsync($"BlueskyRefreshToken_{user.Id}", refreshJwt, bskyRefreshCacheOptions, cts.Token);

        try
        {
            await SeedDefaultFeedsAsync(user.Id);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to seed default saved feeds for user {UserId}", user.Id);
        }

        return MapToAuthResponse(user, token, refreshToken, false);
    }


    public async Task<AuthResponse?> LoginAsync(LoginRequest request)
    {
        // Proxy to Bluesky createSession
        using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new {
            identifier = request.Identifier,
            password = request.Password
        }), Encoding.UTF8, "application/json");

        var response = await httpClient.PostAsync("https://bsky.social/xrpc/com.atproto.server.createSession", content);
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync();
            throw new UnauthorizedAccessException(ParseBlueskyError("Bluesky Login Failed", errorBody));
        }

        var bskySession = await System.Text.Json.JsonSerializer.DeserializeAsync<System.Text.Json.JsonElement>(await response.Content.ReadAsStreamAsync());
        
        string did = bskySession.GetProperty("did").GetString()!;
        string handle = bskySession.GetProperty("handle").GetString()!;
        string email = bskySession.TryGetProperty("email", out var emailProp) ? emailProp.GetString()! : $"{handle}@bluesky.local";
        string accessJwt = bskySession.GetProperty("accessJwt").GetString()!;
        string refreshJwt = bskySession.GetProperty("refreshJwt").GetString()!;
        bool emailConfirmed = bskySession.TryGetProperty("emailConfirmed", out var confirmedProp) && confirmedProp.GetBoolean();

        var user = await _unitOfWork.Users.GetByDidAsync(did) ?? await _unitOfWork.Users.GetByHandleAsync(handle);

        // Resolve admin role from ADMIN_HANDLES configuration (used for both new and existing users)
        var adminConfig = _configuration["ADMIN_HANDLES"] ?? _configuration["AdminHandles"] ?? Environment.GetEnvironmentVariable("ADMIN_HANDLES");
        var isAdminHandle = false;
        if (!string.IsNullOrWhiteSpace(adminConfig))
        {
            var adminList = adminConfig.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var uname = handle.Contains(".") ? handle.Split('.')[0] : handle;
            isAdminHandle = adminList.Any(a =>
                a.Equals(handle, StringComparison.OrdinalIgnoreCase) ||
                a.Equals(email, StringComparison.OrdinalIgnoreCase) ||
                a.Equals(uname, StringComparison.OrdinalIgnoreCase));
        }

        if (user == null)
        {
            user = new User
            {
                Id = Guid.NewGuid(),
                Did = did,
                Handle = handle,
                Email = email,
                Username = handle.Contains(".") ? handle.Split('.')[0] : handle,
                DisplayName = handle,
                CreatedAt = DateTime.UtcNow,
                IsBanned = false,
                Role = isAdminHandle ? "admin" : "user",
                PasswordHash = "PROXY_ACCOUNT",
                Salt = "PROXY_ACCOUNT",
                BlueskyAccessToken = accessJwt,
                BlueskyRefreshToken = refreshJwt,
                EmailConfirmed = emailConfirmed
            };
            user.UserSetting = new UserSetting { UserId = user.Id, AppLanguage = "en", ThemeMode = "system" };
            await _unitOfWork.Users.AddAsync(user);
        }
        else
        {
            if (user.IsBanned) throw new UnauthorizedAccessException("Your account has been banned locally.");

            // Ensure no stale stub row holds the incoming handle before updating
            var conflictingHandleUser = await _unitOfWork.Users.Query()
                .FirstOrDefaultAsync(u => u.Handle == handle && u.Id != user.Id);
            if (conflictingHandleUser != null)
            {
                conflictingHandleUser.Handle = $"{conflictingHandleUser.Handle}_{Guid.NewGuid():N}_old";
                _unitOfWork.Users.Update(conflictingHandleUser);
            }

            user.Handle = handle;
            user.BlueskyAccessToken = accessJwt;
            user.BlueskyRefreshToken = refreshJwt;
            user.EmailConfirmed = emailConfirmed;
            // Sync real email from PDS session (overwrite any fake placeholder) if not already held by another row
            if (!string.IsNullOrEmpty(email) &&
                (string.IsNullOrEmpty(user.Email) || user.Email.EndsWith("@remote.bsky.social") || user.Email.StartsWith("did:")))
            {
                var emailTaken = await _unitOfWork.Users.Query()
                    .AnyAsync(u => u.Email == email && u.Id != user.Id);
                if (!emailTaken)
                {
                    user.Email = email;
                }
            }

            // Auto-promote handle to admin if configured
            if (isAdminHandle)
            {
                user.Role = "admin";
            }

            _unitOfWork.Users.Update(user);
        }

        // Sync Profile Metadata (DisplayName, Avatar)
        try
        {
            var profileResponse = await _xrpcProxy.ProxyRequestAsync(did, "app.bsky.actor.getProfile", new Dictionary<string, string?> { { "actor", did } }, accessJwt);
            if (profileResponse.Success)
            {
                var profileJson = profileResponse.Content;
                using var profileDoc = JsonDocument.Parse(profileJson);
                var profileRoot = profileDoc.RootElement;

                if (profileRoot.TryGetProperty("displayName", out var dn)) user.DisplayName = dn.GetString();
                if (profileRoot.TryGetProperty("avatar", out var av)) user.AvatarUrl = av.GetString();
                if (profileRoot.TryGetProperty("description", out var bio)) user.Bio = bio.GetString();
                if (profileRoot.TryGetProperty("banner", out var banner)) user.CoverImageUrl = banner.GetString();

                var syncedLinks = UserService.ParseProfileLinksFromActorElement(profileRoot, user.Id);
                var existingLinks = await _unitOfWork.ProfileLinks.Query()
                    .Where(l => l.UserId == user.Id)
                    .ToListAsync();
                foreach (var oldLink in existingLinks)
                {
                    _unitOfWork.ProfileLinks.Remove(oldLink);
                }
                user.ProfileLinks.Clear();
                foreach (var link in syncedLinks)
                {
                    await _unitOfWork.ProfileLinks.AddAsync(link);
                    user.ProfileLinks.Add(link);
                }
            }
        }
        catch (Exception ex)
        {
            System.Console.WriteLine($"[AuthService] Failed to sync profile metadata during login: {ex.Message}");
        }

        await _unitOfWork.CompleteAsync();

        // Log access event (fire-and-forget, never crashes login)
        try
        {
            using var logScope = _scopeFactory.CreateScope();
            var httpCtxAccessor = logScope.ServiceProvider.GetService<Microsoft.AspNetCore.Http.IHttpContextAccessor>();
            var httpCtx = httpCtxAccessor?.HttpContext;
            var ip = httpCtx?.Connection.RemoteIpAddress?.ToString() ?? 
                     httpCtx?.Request.Headers["X-Forwarded-For"].FirstOrDefault() ?? "unknown";
            var ua = httpCtx?.Request.Headers["User-Agent"].ToString();
            var logSvc = logScope.ServiceProvider.GetRequiredService<IAccessLogService>();
            await logSvc.LogAsync(user.Id, user.Handle, ip, ua, "login");
        }
        catch { /* never let logging fail login */ }

        // Broadcast Real-time Profile Update (Sync from Bluesky)
        var userDto = new UserDto(user.Id, user.Username, user.Handle, user.Email, user.DisplayName, user.AvatarUrl, user.CoverImageUrl, user.Bio, user.Location, user.Website, user.DateOfBirth, user.FollowersCount, user.FollowingCount, user.PostsCount, user.Role, null, user.IsVerified, user.Did)
        {
            ProfileLinks = UserDto.MapProfileLinks(user.ProfileLinks)
        };
        await _postHubContext.Clients.All.SendAsync("UserUpdated", userDto);

        var token = GenerateJwtToken(user, request.RememberMe);
        var refreshToken = await GenerateAndSaveRefreshToken(user.Id, request.RememberMe);

        var bskyAccessCacheOptions = new DistributedCacheEntryOptions { 
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(110) 
        };
        var bskyRefreshCacheOptions = new DistributedCacheEntryOptions { 
            AbsoluteExpirationRelativeToNow = request.RememberMe ? TimeSpan.FromDays(30) : TimeSpan.FromDays(7) 
        };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _cache.SetStringAsync($"BlueskyToken_{user.Id}", accessJwt, bskyAccessCacheOptions, cts.Token);
        await _cache.SetStringAsync($"BlueskyRefreshToken_{user.Id}", refreshJwt, bskyRefreshCacheOptions, cts.Token);

        // [CACHE INVALIDATION] Clear feeds on login to ensure account switches (or re-logins) 
        // pull fresh data from the PDS instead of stale cached data.
        await _cache.RemoveAsync($"Timeline_{user.Id}", cts.Token);
        await _cache.RemoveAsync($"Following_{user.Id}", cts.Token);
        await _cache.RemoveAsync($"BlueskyTimeline_{user.Id}", cts.Token);

        try
        {
            using var syncScope = _scopeFactory.CreateScope();
            var userService = syncScope.ServiceProvider.GetRequiredService<IUserService>();
            user.UserSetting = await userService.SyncSettingsFromAtProtoAsync(user.Id, accessJwt, cts.Token);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[AuthService] Failed to sync moderation preferences during login for {UserId}", user.Id);
        }

        return MapToAuthResponse(user, token, refreshToken, request.RememberMe);
    }

    public async Task<AuthResponse?> RefreshTokenAsync(string refreshToken)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var userIdString = await _cache.GetStringAsync($"RefreshToken_{refreshToken}", cts.Token);
        if (string.IsNullOrEmpty(userIdString)) return null;

        // [SECURITY/STABILITY] Refresh Token Rotation Grace Period:
        // [MULTI-ACCOUNT SAFETY] Set a grace period for the OLD token so concurrent 
        // requests (or another device/tab) don't immediately fail.
        // Increased to 60s to allow frontend AccountManager more time to sync updated tokens.
        await _cache.SetStringAsync($"RefreshToken_{refreshToken}", userIdString, new DistributedCacheEntryOptions {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(60)
        }, cts.Token);

        var userId = Guid.Parse(userIdString.Split('|')[0]);
        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        if (user == null) return null;

        // Persist rememberMe status if it was encoded in the value
        bool rememberMe = userIdString.Contains("|") && bool.Parse(userIdString.Split('|')[1]);

        var newToken = GenerateJwtToken(user, rememberMe);
        var newRefreshToken = await GenerateAndSaveRefreshToken(user.Id, rememberMe);
        
        // Synchronize Bluesky session refresh
        if (!string.IsNullOrEmpty(user.Did))
        {
            var semaphore = UserService._tokenRefreshLocks.GetOrAdd(user.Id, _ => new SemaphoreSlim(1, 1));
            // Wait up to 45 seconds for the lock, to avoid timing out during a slow Bluesky refresh
            if (await semaphore.WaitAsync(TimeSpan.FromSeconds(45)))
            {
                try
                {
                    using var ctsSync = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    var bskyRefreshToken = await _cache.GetStringAsync($"BlueskyRefreshToken_{user.Id}", ctsSync.Token);
                    
                    if (string.IsNullOrEmpty(bskyRefreshToken))
                    {
                        // Fallback: recover from DB if cache expired
                        bskyRefreshToken = user.BlueskyRefreshToken;
                        if (!string.IsNullOrEmpty(bskyRefreshToken))
                        {
                            _logger.LogInformation("Recovered Bluesky refresh token from database for user {UserId}", user.Id);
                        }
                    }

                    if (!string.IsNullOrEmpty(bskyRefreshToken))
                    {
                        try 
                        {
                            using var ctsProxy = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                            var refreshResult = await _xrpcProxy.ProxyRequestAsync(
                                user.Did, 
                                "com.atproto.server.refreshSession", 
                                new Dictionary<string, string?>(), 
                                bskyRefreshToken, 
                                "POST"
                            );
                            
                            if (refreshResult.Success)
                            {
                                var bskySession = JsonSerializer.Deserialize<JsonElement>(refreshResult.Content);
                                string nextAccessJwt = bskySession.GetProperty("accessJwt").GetString()!;
                                string nextRefreshJwt = bskySession.GetProperty("refreshJwt").GetString()!;
                                
                                if (bskySession.TryGetProperty("emailConfirmed", out var eco))
                                {
                                    user.EmailConfirmed = eco.GetBoolean();
                                }

                                // [FIX] Persist fresh tokens to DB for long-term recovery
                                user.BlueskyAccessToken = nextAccessJwt;
                                user.BlueskyRefreshToken = nextRefreshJwt;

                                _unitOfWork.Users.Update(user);
                                await _unitOfWork.CompleteAsync();

                                var bskyAccessCacheOptions = new DistributedCacheEntryOptions { 
                                    AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(110) 
                                };
                                var bskyRefreshCacheOptions = new DistributedCacheEntryOptions { 
                                    AbsoluteExpirationRelativeToNow = rememberMe ? TimeSpan.FromDays(30) : TimeSpan.FromDays(7) 
                                };
                                using var ctsSet = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                                await _cache.SetStringAsync($"BlueskyToken_{user.Id}", nextAccessJwt, bskyAccessCacheOptions, ctsSet.Token);
                                await _cache.SetStringAsync($"BlueskyRefreshToken_{user.Id}", nextRefreshJwt, bskyRefreshCacheOptions, ctsSet.Token);
                                _logger.LogInformation("Successfully refreshed and PERSISTED Bluesky session for user {UserId}", user.Id);
                            }
                            else
                            {
                                _logger.LogWarning("Failed to refresh Bluesky session for user {UserId}. Status: {Status}, Body: {Body}", user.Id, refreshResult.StatusCode, refreshResult.Content);
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Error refreshing Bluesky session for user {UserId}", user.Id);
                        }
                    }
                }
                finally
                {
                    semaphore.Release();
                }
            }
            else
            {
                _logger.LogWarning("[AuthService] Timeout waiting for refresh lock during session refresh for {UserId}", user.Id);
            }
        }

        user.LastLoginAt = DateTime.UtcNow;
        _unitOfWork.Users.Update(user);
        await _unitOfWork.CompleteAsync();

        return MapToAuthResponse(user, newToken, newRefreshToken, rememberMe);
    }


    public async Task<AuthResponse?> GetUserProfileAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await _unitOfWork.Users.Query()
            .Include(u => u.UserSetting)
            .FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user == null) return null;

        var token = await _xrpcProxy.ResolvePdsEndpointAsync(user.Did ?? "", false); // Basic check
        var profileResponse = await _xrpcProxy.ProxyRequestAsync(
            user.Did ?? "",
            "app.bsky.actor.getProfile",
            new Dictionary<string, string?> { { "actor", user.Did } },
            user.BlueskyAccessToken,
            "GET",
            null,
            userId,
            ct
        );
        if (profileResponse.Success)
        {
            var profileJson = profileResponse.Content;
            using var profileDoc = JsonDocument.Parse(profileJson);
            var profileRoot = profileDoc.RootElement;

            if (profileRoot.TryGetProperty("displayName", out var dn)) user.DisplayName = dn.GetString();
            if (profileRoot.TryGetProperty("avatar", out var av)) user.AvatarUrl = av.GetString();
            
            await _unitOfWork.CompleteAsync();

            // Broadcast Real-time Profile Sync
            var userDtoSync = new UserDto(user.Id, user.Username, user.Handle, user.Email, user.DisplayName, user.AvatarUrl, user.CoverImageUrl, user.Bio, user.Location, user.Website, user.DateOfBirth, user.FollowersCount, user.FollowingCount, user.PostsCount, user.Role, null, user.IsVerified, user.Did);
            await _postHubContext.Clients.All.SendAsync("UserUpdated", userDtoSync, ct);
        }

        return MapToAuthResponse(user, "", ""); // No new tokens needed for a profile sync
    }

    public async Task<HandshakeResponse?> GetUserHandshakeAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await _unitOfWork.Users.Query()
            .Include(u => u.UserSetting)
            .Include(u => u.ProfileLinks)
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user == null) return null;

        // Global handshake cap: 8 seconds (allows WAN token refresh and metadata to settle cleanly)
        using var globalCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var finalLinkedCts = CancellationTokenSource.CreateLinkedTokenSource(globalCts.Token, ct);
        var globalToken = finalLinkedCts.Token;

        // [PERF] Fire the Bluesky token refresh in the background.
        // [FIX] We use CancellationToken.None instead of globalToken to ensure that even if the 
        // handshake request returns (or times out at 3s), the token refresh continues to completion.
        // This prevents a cycle where tokens are stale and refreshes are constantly cancelled.
        _ = Task.Run(async () => {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                // Pass None to decouple from the 3s request-scoped timeout
                await scope.ServiceProvider.GetRequiredService<IUserService>().GetOrRefreshBlueskyTokenAsync(userId, false, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Background token refresh failed during handshake for user {UserId}.", userId);
            }
        }, CancellationToken.None);

        var sw = Stopwatch.StartNew();

        // [FIX] Trust local database instead of fetching from Bluesky's remote API during handshake.
        var profile = MapToAuthResponse(user, "", "");

        // Launch metadata tasks
        // Trending is already cached in memory, no need for Task.Run
        var trending = _scopeFactory.CreateScope().ServiceProvider.GetRequiredService<ITrendingService>().GetTrendingData();

        var feedsTask = Task.Run(async () => {
             using var scope = _scopeFactory.CreateScope();
             return await scope.ServiceProvider.GetRequiredService<IFeedService>().GetUserFeedsAsync(userId, false, globalToken);
        }, globalToken);

        var countTask = Task.Run(async () => {
             using var scope = _scopeFactory.CreateScope();
             return await scope.ServiceProvider.GetRequiredService<INotificationService>().GetUnreadCountAsync(userId, globalToken);
        }, globalToken);

        var mutedWordsTask = Task.Run(async () => {
             using var scope = _scopeFactory.CreateScope();
             return await scope.ServiceProvider.GetRequiredService<IUserService>().GetMutedWordsAsync(userId, globalToken);
        }, globalToken);

        var settingsSyncTask = Task.Run(async () => {
             using var scope = _scopeFactory.CreateScope();
             return await scope.ServiceProvider.GetRequiredService<IUserService>().SyncSettingsFromAtProtoAsync(userId, null, globalToken);
        }, globalToken);

        try
        {
            var allTasks = Task.WhenAll(feedsTask, countTask, mutedWordsTask, settingsSyncTask);
            var completedTask = await Task.WhenAny(allTasks, Task.Delay(TimeSpan.FromSeconds(8), ct));

            if (completedTask == allTasks)
            {
                await allTasks;
            }
            else
            {
                if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                await globalCts.CancelAsync();
                _logger.LogWarning("Handshake hard timeout (8s) reached for user {UserId}. Returning partial data.", userId);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("Handshake partially timed out for user {UserId}.", userId);
        }

        // Extract results safely (using default values if they timed out)
        var allFeeds = feedsTask.IsCompletedSuccessfully ? await feedsTask : new List<FeedDto>();
        var unreadCount = countTask.IsCompletedSuccessfully ? await countTask : 0;
        var mutedWordsList = mutedWordsTask.IsCompletedSuccessfully ? await mutedWordsTask : new List<MutedWord>();

        sw.Stop();
        _logger.LogInformation("[HandshakePerf] User {UserId} completed in {ElapsedMs}ms. Tasks: Feeds={Feeds}, Unread={Unread}, Mutes={Mutes}", 
            userId, sw.ElapsedMilliseconds, feedsTask.IsCompletedSuccessfully, countTask.IsCompletedSuccessfully, mutedWordsTask.IsCompletedSuccessfully);


        if (profile == null) return null;

        var pinnedFeeds = allFeeds.Where(f => f.IsPinned).ToList();
        var mutedWordDtos = mutedWordsList.Select(m => new MutedWordDto(
            m.Id, 
            m.Word, 
            m.MuteBehavior, 
            m.CreatedAt, 
            m.Targets, 
            m.ExpiresAt, 
            m.ExcludeFollowing
        )).ToList();

        var latestSettings = settingsSyncTask.IsCompletedSuccessfully
            ? UserSettingDto.FromModel(await settingsSyncTask)
            : profile.Settings;

        return new HandshakeResponse(
            profile.User,
            latestSettings,
            pinnedFeeds,
            unreadCount,
            trending.Topics,
            mutedWordDtos
        );
    }

    private async Task SeedDefaultFeedsAsync(Guid userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var feedService = scope.ServiceProvider.GetRequiredService<IFeedService>();
        await feedService.PinFeedAsync(userId, Guid.Empty, "following");
        await feedService.PinFeedAsync(userId, Guid.Empty, "discover");
    }

    public async Task LogoutAsync(string refreshToken)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _cache.RemoveAsync($"RefreshToken_{refreshToken}", cts.Token);
    }

    private async Task<string> GenerateAndSaveRefreshToken(Guid userId, bool rememberMe = false)
    {
        var randomNumber = new byte[32];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(randomNumber);
        var refreshToken = Convert.ToBase64String(randomNumber);

        var cacheOptions = new DistributedCacheEntryOptions
        {
            // If rememberMe is checked, extend refresh token to 365 days (1 year), else keep it at 7 days
            AbsoluteExpirationRelativeToNow = rememberMe ? TimeSpan.FromDays(365) : TimeSpan.FromDays(7)
        };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _cache.SetStringAsync($"RefreshToken_{refreshToken}", $"{userId}|{rememberMe}", cacheOptions, cts.Token);
        return refreshToken;
    }

    private AuthResponse MapToAuthResponse(User user, string token, string refreshToken, bool rememberMe = false)
    {
        var userDto = new UserDto(
            user.Id,
            user.Username,
            user.Handle,
            user.Email,
            string.IsNullOrWhiteSpace(user.DisplayName) ? user.Handle : user.DisplayName,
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
            null, // FollowingReference
            user.EmailConfirmed
        )
        {
            ProfileLinks = UserDto.MapProfileLinks(user.ProfileLinks)
        };

        var settingsDto = user.UserSetting != null ? new UserSettingDto(
            user.UserSetting.AdultContentFilter,
            user.UserSetting.EnableAdultContent,
            user.UserSetting.SexuallyExplicitFilter,
            user.UserSetting.GraphicMediaFilter,
            user.UserSetting.NonSexualNudityFilter,
            user.UserSetting.SortReplies,
            user.UserSetting.RequireAltText,
            user.UserSetting.AutoplayVideoGif,
            user.UserSetting.AppLanguage,
            user.UserSetting.ThemeMode,
            user.UserSetting.NotifyLikes,
            user.UserSetting.NotifyFollowers,
            user.UserSetting.NotifyReplies,
            user.UserSetting.NotifyMentions,
            user.UserSetting.NotifyQuotes,
            user.UserSetting.NotifyReposts,
            user.UserSetting.PushNotifyLikes,
            user.UserSetting.PushNotifyFollowers,
            user.UserSetting.PushNotifyReplies,
            user.UserSetting.PushNotifyMentions,
            user.UserSetting.PushNotifyQuotes,
            user.UserSetting.PushNotifyReposts,
            user.UserSetting.InAppNotifyLikes,
            user.UserSetting.InAppNotifyFollowers,
            user.UserSetting.InAppNotifyReplies,
            user.UserSetting.InAppNotifyMentions,
            user.UserSetting.InAppNotifyQuotes,
            user.UserSetting.InAppNotifyReposts,
            user.UserSetting.NotifyActivity,
            user.UserSetting.PushNotifyActivity,
            user.UserSetting.InAppNotifyActivity,
            user.UserSetting.NotifyLikesOfReposts,
            user.UserSetting.PushNotifyLikesOfReposts,
            user.UserSetting.InAppNotifyLikesOfReposts,
            user.UserSetting.NotifyRepostsOfReposts,
            user.UserSetting.PushNotifyRepostsOfReposts,
            user.UserSetting.InAppNotifyRepostsOfReposts,
            user.UserSetting.NotifyOthers,
            user.UserSetting.PushNotifyOthers,
            user.UserSetting.InAppNotifyOthers,
            user.UserSetting.DefaultReplyRestriction,
            user.UserSetting.DefaultAllowQuotes,
            user.UserSetting.FontSize,
            user.UserSetting.EnableTrending,
            user.UserSetting.EnableDiscoverVideo,
            user.UserSetting.EnableTreeView,
            user.UserSetting.RequireLogoutVisibility,
            user.UserSetting.HideFromDiscover,
            user.UserSetting.LargerAltBadge,
            user.UserSetting.ShowReplies,
            user.UserSetting.ShowReposts,
            user.UserSetting.ShowQuotePosts,
            user.UserSetting.ShowSampleSavedFeeds,
            UserSettingDto.ParseJson(user.UserSetting.EnabledMediaProviders),
            UserSettingDto.ParseJson(user.UserSetting.SelectedInterests)
        ) : new UserSettingDto(
            AppLanguage: "en",
            ThemeMode: "system",
            NotifyLikes: true,
            NotifyFollowers: true,
            NotifyReplies: true,
            NotifyMentions: true,
            NotifyQuotes: true,
            NotifyReposts: true,
            PushNotifyLikes: true,
            PushNotifyFollowers: true,
            PushNotifyReplies: true,
            PushNotifyMentions: true,
            PushNotifyQuotes: true,
            PushNotifyReposts: true,
            InAppNotifyLikes: true,
            InAppNotifyFollowers: true,
            InAppNotifyReplies: true,
            InAppNotifyMentions: true,
            InAppNotifyQuotes: true,
            InAppNotifyReposts: true,
            NotifyActivity: true,
            PushNotifyActivity: true,
            InAppNotifyActivity: true,
            NotifyLikesOfReposts: true,
            PushNotifyLikesOfReposts: true,
            InAppNotifyLikesOfReposts: true,
            NotifyRepostsOfReposts: true,
            PushNotifyRepostsOfReposts: true,
            InAppNotifyRepostsOfReposts: true,
            NotifyOthers: true,
            PushNotifyOthers: true,
            InAppNotifyOthers: true,
            DefaultReplyRestriction: "anyone",
            DefaultAllowQuotes: true,
            FontSize: 15,
            EnableTrending: true,
            EnableDiscoverVideo: true,
            EnableTreeView: false,
            RequireLogoutVisibility: false,
            HideFromDiscover: false,
            LargerAltBadge: false,
            ShowReplies: true,
            ShowReposts: true,
            ShowQuotePosts: true,
            ShowSampleSavedFeeds: false
        );

        return new AuthResponse(userDto, settingsDto, token, refreshToken, rememberMe);
    }

    private string GenerateJwtToken(User user, bool rememberMe = false)
    {
        var tokenHandler = new JwtSecurityTokenHandler();
        var key = Encoding.UTF8.GetBytes(_configuration["Jwt:Key"] ?? throw new InvalidOperationException("JWT signing key (Jwt:Key) is not configured."));
        
        // If remember me is true, set a longer-lived JWT token (e.g., 7 days)
        // Otherwise, keep it short (e.g., 2 hours)
        var expires = rememberMe ? DateTime.UtcNow.AddDays(7) : DateTime.UtcNow.AddHours(2);

        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim("sub", user.Id.ToString()),
                new Claim(ClaimTypes.Email, user.Email),
                new Claim("handle", user.Handle),
                new Claim("did", user.Did),
                new Claim(ClaimTypes.Role, user.Role)
            }),
            Expires = expires,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256Signature),
            Issuer = _configuration["Jwt:Issuer"],
            Audience = _configuration["Jwt:Audience"]
        };
        var token = tokenHandler.CreateToken(tokenDescriptor);
        return tokenHandler.WriteToken(token);
    }

    private string ParseBlueskyError(string prefix, string errorBody)
    {
        try
        {
            using var doc = JsonDocument.Parse(errorBody);
            if (doc.RootElement.TryGetProperty("message", out var message))
            {
                return $"{prefix}: {message.GetString()}";
            }
        }
        catch
        {
            // Fallback if not valid JSON or doesn't have message
        }
        return $"{prefix}: {errorBody}";
    }

}





