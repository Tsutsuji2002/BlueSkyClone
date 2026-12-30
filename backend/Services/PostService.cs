using BSkyClone.DTOs;
using BSkyClone.Models;
using BSkyClone.UnitOfWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.SignalR;
using BSkyClone.Hubs;
using System.Text.RegularExpressions;
using System.Text;
using BSkyClone.Utilities;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Caching.Distributed;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;

namespace BSkyClone.Services;

/// <summary>Helper record for parallelized interaction (like/repost) DB query results.</summary>
internal sealed class PostInteractionItem
{
    public Guid PostId { get; set; }
    public string? Uri { get; set; }
    public string? SubjectTid { get; set; }
    public string InteractionUri { get; set; } = "";
}

/// <summary>Helper record for DID→Follow-URI mapping.</summary>
internal sealed class DidUriItem
{
    public string? Did { get; set; }
    public string? Uri { get; set; }
}

/// <summary>Helper record for user bookmark DB query results.</summary>
internal sealed class BookmarkItem
{
    public Guid PostId { get; set; }
    public string? Tid { get; set; }
    public string? Uri { get; set; }
}

public class PostService : IPostService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IWebHostEnvironment _environment;
    private readonly IHubContext<ChatHub> _hubContext;
    private readonly IHubContext<PostHub> _postHubContext;
    private readonly ILinkService _linkService;
    private readonly ICacheService _cacheService;
    private readonly ICategorizationService _categorizationService;
    private readonly ISearchService _searchService;
    private readonly IRepoManager _repoManager;
    private readonly IXrpcProxyService _xrpcProxy;
    private readonly ILabelingService _labelingService;
    private readonly IUserService _userService;
    private readonly ILogger<PostService> _logger;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly INotificationService _notificationService;
    private readonly string _localDomain;
    private readonly Microsoft.Extensions.Caching.Distributed.IDistributedCache _distributedCache;
    private readonly IHttpClientFactory _httpClientFactory;
    private static readonly SemaphoreSlim _resolutionSemaphore = new SemaphoreSlim(20, 20);

    private string NormalizeUri(string uri)
    {
        if (string.IsNullOrEmpty(uri)) return uri;
        uri = uri.Trim();
        if (!uri.StartsWith("at://", StringComparison.OrdinalIgnoreCase)) return uri;

        var parts = uri.Substring(5).Split('/');
        if (parts.Length < 3) return uri;

        var didOrHandle = parts[0];
        // DETECT CORRUPTION: if it starts with did:plc: but has a dot after it, it's a handle-based DID corruption
        // e.g. at://did:plc:tsutsuji2002.bsky.social/app.bsky.feed.post/123 -> at://tsutsuji2002.bsky.social/app.bsky.feed.post/123
        if (didOrHandle.StartsWith("did:plc:", StringComparison.OrdinalIgnoreCase) && didOrHandle.Contains("."))
        {
            var handle = didOrHandle.Substring(8);
            _logger.LogWarning("[NormalizeUri] Detected DID-prefixed handle corruption: {OldUri}, fixing to handle-based URI.", uri);
            return $"at://{handle}/{parts[1]}/{string.Join("/", parts.Skip(2))}";
        }

        return uri;
    }

    public PostService(IUnitOfWork unitOfWork, IWebHostEnvironment environment, IHubContext<ChatHub> hubContext, IHubContext<PostHub> postHubContext, ILinkService linkService, ICacheService cacheService, ICategorizationService categorizationService, ISearchService searchService, IRepoManager repoManager, IXrpcProxyService xrpcProxy, ILabelingService labelingService, IUserService userService, ILogger<PostService> logger, IServiceScopeFactory scopeFactory, INotificationService notificationService, IConfiguration configuration, Microsoft.Extensions.Caching.Distributed.IDistributedCache distributedCache, IHttpClientFactory httpClientFactory)
    {
        _unitOfWork = unitOfWork;
        _environment = environment;
        _hubContext = hubContext;
        _postHubContext = postHubContext;
        _linkService = linkService;
        _cacheService = cacheService;
        _categorizationService = categorizationService;
        _searchService = searchService;
        _repoManager = repoManager;
        _xrpcProxy = xrpcProxy;
        _labelingService = labelingService;
        _userService = userService;
        _logger = logger;
        _scopeFactory = scopeFactory;
        _notificationService = notificationService;
        _localDomain = configuration["DomainName"] ?? "bskyclone.site";
        _distributedCache = distributedCache;
        _httpClientFactory = httpClientFactory;
    }
    public async IAsyncEnumerable<PostDto> GetTimelineStreamAsync(Guid userId, int skip = 0, int take = 30, string? cursor = null, bool bypassCache = false, bool skipDeepResolution = false, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        // FAST STREAMING: cache-first, no enrichment — same approach as GetUserPostsStreamAsync.
        // C# requires yields outside try/catch, so data collection is delegated to a helper.
        var (posts, nextCursor) = await FetchTimelineForStreamAsync(userId, skip, take, cursor, bypassCache, ct);

        foreach (var post in posts)
        {
            if (ct.IsCancellationRequested) yield break;
            yield return post;
        }

        if (!string.IsNullOrEmpty(nextCursor))
            yield return new PostDto { Id = Guid.Empty, Content = $"__cursor__:{nextCursor}" };
    }

    private async Task<(List<PostDto> Posts, string? Cursor)> FetchTimelineForStreamAsync(Guid userId, int skip, int take, string? cursor, bool bypassCache, CancellationToken ct)
    {
        try
        {
            // Step 1: Check raw cache (no enrichment overhead)
            var rawCacheKey = $"BlueskyTimeline_{userId}_{skip}_{take}_{cursor ?? "root"}";
            if (!bypassCache)
            {
                var cachedJson = await _distributedCache.GetStringAsync(rawCacheKey, ct);
                if (!string.IsNullOrEmpty(cachedJson))
                {
                    try
                    {
                        var cached = System.Text.Json.JsonSerializer.Deserialize<PagedPostDto>(cachedJson);
                        if (cached?.Posts != null && cached.Posts.Any())
                        {
                            _logger.LogInformation("[GetTimelineStreamAsync] Cache hit: {Count} posts for user {UserId}", cached.Posts.Count(), userId);
                            var window = cached.Posts.Skip(skip).Take(take).ToList();
                            return (window, cached.Cursor);
                        }
                    }
                    catch { /* bad cache - fall through */ }
                }
            }

            // Step 2: Fetch from BlueSky API
            var user = await _unitOfWork.Users.GetByIdAsync(userId);
            if (user == null || string.IsNullOrEmpty(user.Did))
            {
                _logger.LogWarning("[GetTimelineStreamAsync] User or DID not found for {UserId}.", userId);
                return (new List<PostDto>(), null);
            }

            var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId, false, ct);
            if (string.IsNullOrEmpty(token))
            {
                _logger.LogWarning("[GetTimelineStreamAsync] No token for {UserId}, falling back to local.", userId);
                var fallback = await BuildTimelineFallbackFromFollowingAsync(user, skip, take, ct);
                return (fallback.ToList(), null);
            }

            var fetchLimit = string.IsNullOrEmpty(cursor) ? Math.Clamp(skip + take + 10, 30, 100) : Math.Max(take + 10, 30);
            var queryArgs = new Dictionary<string, string?> { { "limit", fetchLimit.ToString() } };
            if (!string.IsNullOrEmpty(cursor)) queryArgs["cursor"] = cursor;

            var result = await _xrpcProxy.ProxyRequestAsync(user.Did, "app.bsky.feed.getTimeline", queryArgs, token, "GET", null, userId, ct);
            if (!result.Success) return (new List<PostDto>(), null);

            using var doc = JsonDocument.Parse(result.Content);
            var posts = doc.RootElement.TryGetProperty("feed", out var feedArray) ? MapBlueskyFeed(feedArray) : new List<PostDto>();
            var nextCursor = doc.RootElement.TryGetProperty("cursor", out var c) ? c.GetString() : null;
            var resultDto = new PagedPostDto { Posts = posts, Cursor = nextCursor };

            // Cache raw result for next visit (2 min TTL)
            _ = _distributedCache.SetStringAsync(rawCacheKey,
                System.Text.Json.JsonSerializer.Serialize(resultDto),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2) }, ct);

            var page = posts.Skip(string.IsNullOrEmpty(cursor) ? skip : 0).Take(take).ToList();
            return (page, nextCursor);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[GetTimelineStreamAsync] Fetch failed for user {UserId}", userId);
            return (new List<PostDto>(), null);
        }
    }


    public async Task<PagedPostDto> GetTimelineAsync(Guid userId, int skip = 0, int take = 30, string? cursor = null, bool bypassCache = false, bool skipDeepResolution = false, CancellationToken ct = default)
    {
        try
        {
            // [PERF] Cache the fully enriched result to avoid re-running EnrichAndFilterPostsAsync (DB queries) on every request.
            // Raw post cache key (from Bluesky PDS): 2 min TTL
            var rawCacheKey = $"BlueskyTimeline_{userId}_{skip}_{take}_{cursor ?? "root"}";
            // Enriched result cache key (includes viewer state): 90s TTL (initial page), 60s for pages
            var enrichedCacheKey = $"BlueskyTimelineEnriched_{userId}_{skip}_{take}_{cursor ?? "root"}";
            PagedPostDto? resultDto = null;

            if (!bypassCache)
            {
                var enrichedJson = await _distributedCache.GetStringAsync(enrichedCacheKey, ct);
                if (!string.IsNullOrEmpty(enrichedJson))
                {
                    try { return System.Text.Json.JsonSerializer.Deserialize<PagedPostDto>(enrichedJson) ?? new PagedPostDto(); } catch { }
                }
            }

            string? token = null;
            User? user = null;

            if (!bypassCache)
            {
                var cachedJson = await _distributedCache.GetStringAsync(rawCacheKey, ct);
                if (!string.IsNullOrEmpty(cachedJson))
                {
                    try { resultDto = System.Text.Json.JsonSerializer.Deserialize<PagedPostDto>(cachedJson); } catch { }
                }
            }

            if (resultDto == null)
            {
                user = await _unitOfWork.Users.GetByIdAsync(userId);
                if (user == null || string.IsNullOrEmpty(user.Did))
                {
                    _logger.LogWarning("[GetTimelineAsync] User or DID not found for {UserId}.", userId);
                    return new PagedPostDto();
                }
                token = await _userService.GetOrRefreshBlueskyTokenAsync(userId, false, ct);
                if (string.IsNullOrEmpty(token))
                {
                    _logger.LogWarning("[GetTimelineAsync] Failed to refresh/get token for user {UserId}.", userId);
                    var fallbackPosts = await BuildTimelineFallbackFromFollowingAsync(user, skip, take, ct);
                    resultDto = new PagedPostDto { Posts = fallbackPosts };
                }
                else
                {
                    var fetchLimit = string.IsNullOrEmpty(cursor) ? Math.Clamp(skip + take + 10, 30, 100) : Math.Max(take + 10, 30);
                    var queryArgs = new Dictionary<string, string?> { { "limit", fetchLimit.ToString() } };
                    if (!string.IsNullOrEmpty(cursor)) queryArgs["cursor"] = cursor;

                    var result = await _xrpcProxy.ProxyRequestAsync(
                        user.Did,
                        "app.bsky.feed.getTimeline",
                        queryArgs,
                        token,
                        "GET",
                        null,
                        userId,
                        ct
                    );

                    if (!result.Success)
                    {
                        _logger.LogError("[GetTimelineAsync] Bluesky proxy failed: {Res}", result.Content);
                        var fallbackPosts = await BuildTimelineFallbackFromFollowingAsync(user, skip, take, ct);
                        resultDto = new PagedPostDto { Posts = fallbackPosts };
                    }
                    else
                    {
                        using var doc = JsonDocument.Parse(result.Content);
                        var posts = doc.RootElement.TryGetProperty("feed", out var feedArray) ? MapBlueskyFeed(feedArray) : new List<PostDto>();
                        var nextCursor = doc.RootElement.TryGetProperty("cursor", out var c) ? c.GetString() : null;

                        if (posts.Count == 0)
                        {
                            _logger.LogInformation("[GetTimelineAsync] Proxy timeline returned no posts for {UserId}; trying fallback feed reconstruction.", userId);
                            posts = await BuildTimelineFallbackFromFollowingAsync(user, skip, take, ct);
                        }
                        
                        resultDto = new PagedPostDto { Posts = posts, Cursor = nextCursor };
                    }
                }

                // Only cache non-empty raw results
                if (resultDto.Posts.Any())
                {
                    await _distributedCache.SetStringAsync(rawCacheKey,
                        System.Text.Json.JsonSerializer.Serialize(resultDto),
                        new Microsoft.Extensions.Caching.Distributed.DistributedCacheEntryOptions
                        { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2) },
                        ct);
                }
            }
            
            token ??= userId != Guid.Empty ? await _userService.GetOrRefreshBlueskyTokenAsync(userId, false, ct) : null;
            
            // [OPTIMIZATION] Greedy Windowed Enrichment: only enrich what we are likely to return 
            // We take a larger buffer (Take + 4) to account for potential mutes/filters.
            var windowStart = string.IsNullOrEmpty(cursor) ? skip : 0;
            var windowSize = take + 30; // [FIX] Larger buffer to ensure we don't return fewer than 'take' unless truly at end.
            var postsToEnrich = resultDto.Posts.Skip(windowStart).Take(windowSize).ToList();

            var enriched = userId != Guid.Empty 
                ? await EnrichAndFilterPostsAsync(postsToEnrich, userId, token, true, true, false, skipDeepResolution, ct) 
                : postsToEnrich;
            
            var paginated = enriched.Take(take).ToList();
            
            var finalDto = new PagedPostDto { Posts = paginated, Cursor = resultDto.Cursor };

            // Cache the enriched result for 90s (initial page) so the next call is instant
            if (paginated.Any())
            {
                var ttl = (skip == 0 && string.IsNullOrEmpty(cursor)) ? TimeSpan.FromSeconds(90) : TimeSpan.FromSeconds(60);
                _ = _distributedCache.SetStringAsync(enrichedCacheKey,
                    System.Text.Json.JsonSerializer.Serialize(finalDto),
                    new Microsoft.Extensions.Caching.Distributed.DistributedCacheEntryOptions
                    { AbsoluteExpirationRelativeToNow = ttl });
            }
            
            return finalDto;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[GetTimelineAsync] Critical Error for user {UserId}", userId);
            return new PagedPostDto();
        }
    }

    private async Task<List<PostDto>> BuildTimelineFallbackFromFollowingAsync(User user, int skip, int take, CancellationToken ct = default)
    {
        try
        {
            using var httpClient = _httpClientFactory.CreateClient();
            httpClient.DefaultRequestHeaders.Add("User-Agent", "BSkyClone/1.0");

            var followedActors = new List<string>();
            string? cursor = null;
            var pageCount = 0;

            // Fetch up to 50 follows (2 pages)
            while (followedActors.Count < 50 && pageCount < 2)
            {
                var url = $"https://public.api.bsky.app/xrpc/app.bsky.graph.getFollows?actor={Uri.EscapeDataString(user.Did)}&limit=25";
                if (!string.IsNullOrWhiteSpace(cursor)) url += $"&cursor={Uri.EscapeDataString(cursor)}";

                using var fetchCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(fetchCts.Token, ct);

                var response = await httpClient.GetAsync(url, linkedCts.Token);
                if (!response.IsSuccessStatusCode) break;

                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("follows", out var follows) && follows.ValueKind == JsonValueKind.Array)
                {
                    foreach (var follow in follows.EnumerateArray())
                    {
                        var actor = follow.TryGetProperty("handle", out var handleProp) ? handleProp.GetString() : follow.TryGetProperty("did", out var didProp) ? didProp.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(actor)) followedActors.Add(actor);
                    }
                }
                cursor = doc.RootElement.TryGetProperty("cursor", out var cursorProp) ? cursorProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(cursor)) break;
                pageCount++;
            }

            var distinctActors = followedActors
                .Where(actor => !string.IsNullOrWhiteSpace(actor))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(12) // Limit to 12 actors for reliability
                .ToList();

            if (distinctActors.Count == 0) return new List<PostDto>();

            var desiredPosts = Math.Clamp(skip + Math.Max(take, 1) * 3, 20, 80);
            var perActor = Math.Max(1, desiredPosts / distinctActors.Count);

            // Process actors in parallel with a strict aggregate timeout
            using var ctsAggregate = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var actorTasks = distinctActors.Select(async actor =>
            {
                try
                {
                    using var ctsActor = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ctsActor.Token, ctsAggregate.Token);
                    
                    var actorFeedUrl = $"https://public.api.bsky.app/xrpc/app.bsky.feed.getAuthorFeed?actor={Uri.EscapeDataString(actor)}&limit={perActor}&filter=posts_no_replies";
                    var actorResponse = await httpClient.GetAsync(actorFeedUrl, linkedCts.Token);
                    if (!actorResponse.IsSuccessStatusCode) return new List<PostDto>();

                    using var actorDoc = JsonDocument.Parse(await actorResponse.Content.ReadAsStringAsync(linkedCts.Token));
                    if (!actorDoc.RootElement.TryGetProperty("feed", out var actorFeed) || actorFeed.ValueKind != JsonValueKind.Array) return new List<PostDto>();
                    return MapBlueskyFeed(actorFeed);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug("[BuildTimelineFallbackFromFollowingAsync] Skip {Actor}: {Msg}", actor, ex.Message);
                    return new List<PostDto>();
                }
            });

            var chunkResults = await Task.WhenAll(actorTasks);
            var feedChunks = chunkResults.Where(r => r != null).ToList();

            return feedChunks
                .SelectMany(posts => posts)
                .GroupBy(post => post.Uri ?? post.Id.ToString())
                .Select(group => group.First())
                .OrderByDescending(post => post.CreatedAt ?? DateTime.MinValue)
                .Take(desiredPosts)
                .ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[BuildTimelineFallbackFromFollowingAsync] Failed for user {UserId}", user.Id);
            return new List<PostDto>();
        }
    }

    public async Task<PagedPostDto> GetUserPostsAsync(string handleOrDid, Guid? viewerId, int skip = 0, int take = 30, string? type = null, string? cursor = null, bool bypassCache = false, bool includePins = false)
    {
        try
        {
            var cacheKey = $"BlueskyAuthorFeed_{handleOrDid}_{type}_{cursor ?? "none"}_{viewerId ?? Guid.Empty}";
            string? token = null;
            PagedPostDto? result = null;

            if (!bypassCache)
            {
                var cachedJson = await _distributedCache.GetStringAsync(cacheKey);
                if (!string.IsNullOrEmpty(cachedJson))
                {
                    try { result = System.Text.Json.JsonSerializer.Deserialize<PagedPostDto>(cachedJson); } catch {}
                }
            }

            if (result == null)
            {
                // [NEW] Local User Fallback: Check if the handle/DID belongs to a local user
                var localUser = await _unitOfWork.Users.Query()
                    .FirstOrDefaultAsync(u => u.Handle == handleOrDid || u.Did == handleOrDid);

                if (localUser != null && (string.IsNullOrEmpty(localUser.Did) || localUser.Did.StartsWith("did:local:")))
                {
                    // Fetch local posts
                    var postsQuery = _unitOfWork.Posts.Query()
                        .Include(p => p.Author)
                        .Include(p => p.PostMedia)
                        .Include(p => p.LinkPreview)
                        .Include(p => p.ReplyToPost).ThenInclude(rp => rp!.Author)
                        .Where(p => p.AuthorId == localUser.Id && (p.IsDeleted == false || p.IsDeleted == null) && !string.IsNullOrEmpty(p.Content));

                    if (type == "replies")
                        postsQuery = postsQuery.Where(p => p.ReplyToPostId != null);
                    else if (type == "media")
                        postsQuery = postsQuery.Where(p => p.PostMedia.Any());
                    else
                        postsQuery = postsQuery.Where(p => p.ReplyToPostId == null);

                    var localPosts = await postsQuery
                        .OrderByDescending(p => p.CreatedAt)
                        .Take(100)
                        .ToListAsync();

                    var mappedPosts = localPosts.Select(p => MapToDto(p)).ToList();

                    // Include local reposts if not filtering for specific types
                    if (string.IsNullOrEmpty(type))
                    {
                        var reposts = await _unitOfWork.Reposts.Query()
                            .Include(r => r.Post).ThenInclude(p => p.Author)
                            .Include(r => r.Post).ThenInclude(p => p.PostMedia)
                            .Include(r => r.Post).ThenInclude(p => p.LinkPreview)
                            .Where(r => r.UserId == localUser.Id)
                            .OrderByDescending(r => r.CreatedAt)
                            .Take(50)
                            .ToListAsync();

                        foreach (var r in reposts)
                        {
                            var dto = MapToDto(r.Post);
                            dto.RepostedBy = new AuthorDto
                            {
                                Id = localUser.Id,
                                Handle = localUser.Handle ?? localUser.Username,
                                DisplayName = localUser.DisplayName,
                                AvatarUrl = localUser.AvatarUrl,
                                Did = localUser.Did
                            };
                            mappedPosts.Add(dto);
                        }
                        mappedPosts = mappedPosts.OrderByDescending(p => p.CreatedAt).ToList();
                    }

                    result = new PagedPostDto { Posts = mappedPosts };
                }
                else
                {
                    token = viewerId.HasValue && viewerId != Guid.Empty ? await _userService.GetOrRefreshBlueskyTokenAsync(viewerId.Value) : null;
                    var baseUrl = string.IsNullOrEmpty(token) ? "https://public.api.bsky.app" : "https://api.bsky.app";

                    using var client = _httpClientFactory.CreateClient();
                    client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone-Backend");
                    if (!string.IsNullOrEmpty(token))
                    {
                        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                    }
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));

                    List<PostDto> mappedPosts;
                    string? remoteCursor = null;

                    if (type == "likes")
                    {
                        // [FIX] Likes must use getActorLikes, NOT getAuthorFeed
                        var likesArgs = new Dictionary<string, string?> { { "actor", handleOrDid }, { "limit", "100" } };
                        if (!string.IsNullOrEmpty(cursor)) likesArgs["cursor"] = cursor;
                        var likesQuery = string.Join("&", likesArgs.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value ?? "")}"));

                        _logger.LogInformation("[GetUserPostsAsync] Fetching likes from getActorLikes for {Actor}", handleOrDid);
                        var likesResponse = await client.GetAsync($"{baseUrl}/xrpc/app.bsky.feed.getActorLikes?{likesQuery}", cts.Token);
                        if (!likesResponse.IsSuccessStatusCode)
                        {
                            _logger.LogWarning("[GetUserPostsAsync] getActorLikes failed: {Status} for {Actor}", likesResponse.StatusCode, handleOrDid);
                            return new PagedPostDto();
                        }
                        var likesJson = await likesResponse.Content.ReadAsStringAsync(cts.Token);
                        using var likesDoc = JsonDocument.Parse(likesJson);
                        var likesBody = likesDoc.RootElement;
                        mappedPosts = likesBody.TryGetProperty("feed", out var likesFeed) ? MapBlueskyFeed(likesFeed) : new List<PostDto>();
                        remoteCursor = likesBody.TryGetProperty("cursor", out var lc) ? lc.GetString() : null;
                        // Mark all as liked
                        foreach (var p in mappedPosts) p.IsLiked = true;
                    }
                    else
                    {
                        var filter = type == "replies" ? "posts_with_replies" : type == "media" ? "posts_with_media" : type == "video" ? "posts_with_video" : "posts_and_author_threads";
                        var queryArgs = new Dictionary<string, string?> 
                        { 
                            { "actor", handleOrDid }, 
                            { "limit", (take > 0 ? take : 30).ToString() }, 
                            { "filter", filter },
                            { "includePins", includePins ? "true" : "false" } 
                        };
                        if (!string.IsNullOrEmpty(cursor)) queryArgs["cursor"] = cursor;
                        var queryStr = string.Join("&", queryArgs.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value ?? "")}"));

                        _logger.LogInformation("[GetUserPostsAsync] Fetching remote feed (getAuthorFeed) for {Actor} with filter={Filter} and includePins=true", handleOrDid, filter);
                        var response = await client.GetAsync($"{baseUrl}/xrpc/app.bsky.feed.getAuthorFeed?{queryStr}", cts.Token);
                        if (!response.IsSuccessStatusCode)
                        {
                            var errContent = await response.Content.ReadAsStringAsync(cts.Token);
                            _logger.LogWarning("[GetUserPostsAsync] Remote feed fetch failed: {Status} for {Actor}. Error: {Error}", response.StatusCode, handleOrDid, errContent);
                            return new PagedPostDto();
                        }
                        var jsonContent = await response.Content.ReadAsStringAsync(cts.Token);
                        using var doc = JsonDocument.Parse(jsonContent);
                        var responseBody = doc.RootElement;
                        mappedPosts = responseBody.TryGetProperty("feed", out var feedArray) ? MapBlueskyFeed(feedArray) : new List<PostDto>();
                        if (type == "replies")
                            mappedPosts = mappedPosts.Where(p => p.ParentPost != null || p.ReplyToPostId != null || !string.IsNullOrEmpty(p.ReplyToHandle)).ToList();
                        remoteCursor = responseBody.TryGetProperty("cursor", out var c) ? c.GetString() : null;
                    }

                    result = new PagedPostDto { Posts = mappedPosts, Cursor = remoteCursor };
                    await _distributedCache.SetStringAsync(cacheKey, System.Text.Json.JsonSerializer.Serialize(result), new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2) });
                }
            }

            // [NEW] Pin logic for Profile Feed: Match vs the Author's pinned post instead of the Viewer's
            var authorUser = await _unitOfWork.Users.Query().AsNoTracking().FirstOrDefaultAsync(u => u.Handle == handleOrDid || u.Did == handleOrDid);
            var pinnedUri = authorUser?.PinnedPostUri;

            var enriched = await EnrichAndFilterPostsAsync(result.Posts.ToList(), viewerId ?? Guid.Empty, token, false, false, !string.IsNullOrEmpty(token));
            var paginated = enriched.Skip(skip).Take(take).ToList();

            if (!string.IsNullOrEmpty(pinnedUri))
            {
                foreach (var p in enriched)
                {
                    if (p.Uri == pinnedUri || (p.Viewer?.Repost == pinnedUri))
                        p.IsPinned = true;
                }
            }

            return new PagedPostDto 
            { 
                Posts = paginated,
                Cursor = result.Cursor 
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[GetUserPostsAsync] Error for {Handle}", handleOrDid);
            return new PagedPostDto();
        }
    }

    public async IAsyncEnumerable<PostDto> GetUserPostsStreamAsync(string handleOrDid, Guid? viewerId, int limit = 30, string? type = null, string? cursor = null, bool includePins = false)
    {
        // FAST STREAMING: no enrichment, cache-first, yield raw BlueSky posts immediately.
        // TTFB drops from 9s to ~1-2s (just the BlueSky API round-trip).
        // C# rule: yields cannot be inside try/catch, so we collect results first, then yield.

        var (posts, nextCursor) = await FetchUserPostsForStreamAsync(handleOrDid, viewerId, limit, type, cursor, includePins);

        foreach (var post in posts)
            yield return post;

        if (!string.IsNullOrEmpty(nextCursor))
            yield return new PostDto { Id = Guid.Empty, Content = $"__cursor__:{nextCursor}" };
    }

    private async Task<(List<PostDto> Posts, string? Cursor)> FetchUserPostsForStreamAsync(string handleOrDid, Guid? viewerId, int limit, string? type, string? cursor, bool includePins)
    {
        try
        {
            // Step 1: Check cache first (same key as GetUserPostsAsync) → near-instant on revisits
            var cacheKey = $"BlueskyAuthorFeed_{handleOrDid}_{type}_{cursor ?? "none"}_{viewerId ?? Guid.Empty}";
            var cachedJson = await _distributedCache.GetStringAsync(cacheKey);
            if (!string.IsNullOrEmpty(cachedJson))
            {
                try
                {
                    var cached = System.Text.Json.JsonSerializer.Deserialize<PagedPostDto>(cachedJson);
                    if (cached?.Posts != null && cached.Posts.Any())
                    {
                        _logger.LogInformation("[GetUserPostsStreamAsync] Cache hit: {Count} posts for {Handle}", cached.Posts.Count(), handleOrDid);
                        return (cached.Posts.Take(limit).ToList(), cached.Cursor);
                    }
                }
                catch { /* bad cache - fall through */ }
            }

            // Step 2: Local user?
            var user = await _unitOfWork.Users.Query()
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Handle == handleOrDid || u.Did == handleOrDid);

            bool isLocalOnly = user != null && (string.IsNullOrEmpty(user.Did) || user.Did.StartsWith("did:local:"));

            if (isLocalOnly && user != null)
            {
                var postsQuery = _unitOfWork.Posts.Query()
                    .Include(p => p.Author).Include(p => p.PostMedia).Include(p => p.LinkPreview)
                    .Include(p => p.ReplyToPost).ThenInclude(rp => rp!.Author)
                    .Where(p => p.AuthorId == user.Id && (p.IsDeleted == false || p.IsDeleted == null) && !string.IsNullOrEmpty(p.Content));

                if (type == "replies") postsQuery = postsQuery.Where(p => p.ReplyToPostId != null);
                else if (type == "media") postsQuery = postsQuery.Where(p => p.PostMedia.Any());
                else postsQuery = postsQuery.Where(p => p.ReplyToPostId == null);

                var localPosts = (await postsQuery.OrderByDescending(p => p.CreatedAt).Take(limit).ToListAsync())
                    .Select(p => MapToDto(p)).ToList();

                return (localPosts, null);
            }

            // Step 3: Remote user — call BlueSky API (no enrichment, raw posts only)
            var token = viewerId.HasValue && viewerId != Guid.Empty
                ? await _userService.GetOrRefreshBlueskyTokenAsync(viewerId.Value)
                : null;

            var baseUrl = string.IsNullOrEmpty(token) ? "https://public.api.bsky.app" : "https://api.bsky.app";
            using var client = _httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone-Backend");
            if (!string.IsNullOrEmpty(token))
                client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            List<PostDto> remotePosts = new();
            string? remoteCursor = null;

            if (type == "likes")
            {
                var args = new Dictionary<string, string?> { { "actor", handleOrDid }, { "limit", limit.ToString() } };
                if (!string.IsNullOrEmpty(cursor)) args["cursor"] = cursor;
                var q = string.Join("&", args.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value ?? "")}"));
                var resp = await client.GetAsync($"{baseUrl}/xrpc/app.bsky.feed.getActorLikes?{q}", cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                    var body = doc.RootElement;
                    remotePosts = body.TryGetProperty("feed", out var feed) ? MapBlueskyFeed(feed) : new();
                    remoteCursor = body.TryGetProperty("cursor", out var c) ? c.GetString() : null;
                    foreach (var p in remotePosts) p.IsLiked = true;
                }
            }
            else
            {
                var filter = type == "replies" ? "posts_with_replies"
                    : type == "media" ? "posts_with_media"
                    : type == "video" ? "posts_with_video"
                    : "posts_and_author_threads";
                var args = new Dictionary<string, string?> { { "actor", handleOrDid }, { "limit", limit.ToString() }, { "filter", filter }, { "includePins", includePins ? "true" : "false" } };
                if (!string.IsNullOrEmpty(cursor)) args["cursor"] = cursor;
                var q = string.Join("&", args.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value ?? "")}"));
                var resp = await client.GetAsync($"{baseUrl}/xrpc/app.bsky.feed.getAuthorFeed?{q}", cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                    var body = doc.RootElement;
                    remotePosts = body.TryGetProperty("feed", out var feed) ? MapBlueskyFeed(feed) : new();
                    remoteCursor = body.TryGetProperty("cursor", out var c) ? c.GetString() : null;
                    if (type == "replies")
                        remotePosts = remotePosts.Where(p => p.ParentPost != null || p.ReplyToPostId != null || !string.IsNullOrEmpty(p.ReplyToHandle)).ToList();
                }
            }

            // Cache for next visit (same TTL as GetUserPostsAsync)
            if (remotePosts.Any())
            {
                try
                {
                    var toCache = new PagedPostDto { Posts = remotePosts, Cursor = remoteCursor };
                    await _distributedCache.SetStringAsync(
                        $"BlueskyAuthorFeed_{handleOrDid}_{type}_{cursor ?? "none"}_{viewerId ?? Guid.Empty}",
                        System.Text.Json.JsonSerializer.Serialize(toCache),
                        new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2) });
                }
                catch { /* non-fatal */ }
            }

            return (remotePosts, remoteCursor);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[GetUserPostsStreamAsync] Fetch failed for {Handle}", handleOrDid);
            return (new List<PostDto>(), null);
        }
    }




    public List<PostDto> MapBlueskyFeed(System.Text.Json.JsonElement feedArray)
    {
        var mappedPosts = new List<PostDto>();
        foreach (var item in feedArray.EnumerateArray())
        {
            try
            {
                if (!item.TryGetProperty("post", out var postObj)) continue;
                
                var postDto = MapBlueskyPost(postObj);
                if (postDto == null) continue;

                // app.bsky.feed.defs#feedViewPost may place OP thread metadata on the feed item or threadContext
                TryApplyOpThreadMetadata(postDto, item);

                // Map Reply context
                if (item.TryGetProperty("reply", out var replyObj) && replyObj.ValueKind != JsonValueKind.Null)
                {
                    if (replyObj.TryGetProperty("root", out var rootObj) && rootObj.ValueKind != JsonValueKind.Null)
                    {
                        postDto.RootPost = MapBlueskyPost(rootObj);
                        postDto.RootPostId = postDto.RootPost?.Uri;
                    }

                    if (replyObj.TryGetProperty("parent", out var parentObj) && parentObj.ValueKind != JsonValueKind.Null)
                    {
                        postDto.ParentPost = MapBlueskyPost(parentObj);
                        postDto.ReplyToPostId = postDto.ParentPost?.Uri;
                        postDto.ReplyToHandle = postDto.ParentPost?.Author?.Handle;
                    }
                }

                // Map Repost reason
                if (item.TryGetProperty("reason", out var reasonObj) && reasonObj.ValueKind != System.Text.Json.JsonValueKind.Null)
                {
                    if (reasonObj.TryGetProperty("$type", out var typeOut))
                    {
                        string type = typeOut.GetString() ?? "";
                        if (type == "app.bsky.feed.defs#reasonRepost")
                        {
                             if (reasonObj.TryGetProperty("by", out var byObj))
                             {
                                 postDto.RepostedBy = new AuthorDto
                                 {
                                     Id = Guid.NewGuid(),
                                     Did = byObj.GetProperty("did").GetString(),
                                     Handle = byObj.GetProperty("handle").GetString()!,
                                     DisplayName = byObj.TryGetProperty("displayName", out var rdn) ? rdn.GetString() : null,
                                     AvatarUrl = byObj.TryGetProperty("avatar", out var rav) ? rav.GetString() : null
                                 };
                             }
                        }
                        else if (type == "app.bsky.feed.defs#reasonPin")
                        {
                            postDto.IsPinned = true;
                        }
                    }
                }

                mappedPosts.Add(postDto);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Failed to map post item: {Err}", ex.Message);
            }
        }
        return mappedPosts;
    }

    public PostDto? MapBlueskyPost(System.Text.Json.JsonElement postObj)
    {
        try
        {
            if (postObj.ValueKind == JsonValueKind.Null) return null;

            if (postObj.TryGetProperty("$type", out var pt))
            {
                var type = pt.GetString();
                if (type == "app.bsky.feed.defs#notFoundPost" || type == "app.bsky.feed.defs#blockedPost")
                {
                    return new PostDto { 
                        IsDeleted = true, 
                        Uri = postObj.TryGetProperty("uri", out var u) ? u.GetString() : null,
                        Content = type == "app.bsky.feed.defs#blockedPost" ? "[Blocked Post]" : "[Post Not Found]"
                    };
                }
            }

            if (!postObj.TryGetProperty("author", out var authorObj)) return null;
            
            // Post records can have 'record' (for postView) or 'value' (for viewRecord)
            JsonElement recordObj;
            if (postObj.TryGetProperty("record", out var r)) recordObj = r;
            else if (postObj.TryGetProperty("value", out var v)) recordObj = v;
            else return null;

            var authorDto = new AuthorDto
            {
                Id = Guid.NewGuid(),
                Did = authorObj.GetProperty("did").GetString(),
                Handle = authorObj.TryGetProperty("handle", out var h) ? h.GetString()! : authorObj.GetProperty("did").GetString()!,
                DisplayName = authorObj.TryGetProperty("displayName", out var dn) ? dn.GetString() : (authorObj.TryGetProperty("handle", out var h2) ? h2.GetString() : authorObj.GetProperty("did").GetString()!),
                AvatarUrl = authorObj.TryGetProperty("avatar", out var av) ? av.GetString() : null,
                IsVerified = authorObj.TryGetProperty("viewer", out var aview) && aview.TryGetProperty("following", out var _), // Simple heuristic
            };

            if (authorObj.TryGetProperty("labels", out var aLabels) && aLabels.ValueKind == JsonValueKind.Array)
            {
                foreach (var lab in aLabels.EnumerateArray())
                    if (lab.TryGetProperty("val", out var val)) authorDto.Labels.Add(val.GetString()?.ToLower() ?? "");
            }

            var likeCount = postObj.TryGetProperty("likeCount", out var lc) ? lc.GetInt32() : 0;
            var repostCount = postObj.TryGetProperty("repostCount", out var rc) ? rc.GetInt32() : 0;
            var replyCount = postObj.TryGetProperty("replyCount", out var rpc) ? rpc.GetInt32() : 0;
            var quoteCount = postObj.TryGetProperty("quoteCount", out var qc) ? qc.GetInt32() : 0;

            var isLiked = false;
            var isReposted = false;
            string? likeUri = null;
            string? repostUri = null;
            if (postObj.TryGetProperty("viewer", out var viewer))
            {
                if (viewer.TryGetProperty("like", out var vl))
                {
                    isLiked = vl.ValueKind != System.Text.Json.JsonValueKind.Null;
                    likeUri = isLiked ? vl.GetString() : null;
                }
                if (viewer.TryGetProperty("repost", out var vr))
                {
                    isReposted = vr.ValueKind != System.Text.Json.JsonValueKind.Null;
                    repostUri = isReposted ? vr.GetString() : null;
                }
            }

            var text = recordObj.TryGetProperty("text", out var t) ? t.GetString() : "";
            var createdAtStr = recordObj.TryGetProperty("createdAt", out var ca) ? ca.GetString() : null;
            DateTime.TryParse(createdAtStr, out var createdAt);
            DateTime? editedAt = TryExtractEditedAt(postObj, recordObj);

            var facets = new List<FacetDto>();
            if (recordObj.TryGetProperty("facets", out var facetsProp) && facetsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var facet in facetsProp.EnumerateArray())
                {
                    var fDto = new FacetDto
                    {
                        Index = new FacetIndexDto
                        {
                            ByteStart = facet.GetProperty("index").GetProperty("byteStart").GetInt32(),
                            ByteEnd = facet.GetProperty("index").GetProperty("byteEnd").GetInt32()
                        }
                    };

                    if (facet.TryGetProperty("features", out var features))
                    {
                        foreach (var feature in features.EnumerateArray())
                        {
                            var type = feature.GetProperty("$type").GetString()!;
                            var tagVal = feature.TryGetProperty("tag", out var ftag) ? ftag.GetString() : null;
                            fDto.Features.Add(new FacetFeatureDto
                            {
                                Type = type,
                                Did = feature.TryGetProperty("did", out var did) ? did.GetString() : null,
                                Tag = tagVal
                            });
                        }
                    }
                    facets.Add(fDto);
                }
            }

            var uri = postObj.TryGetProperty("uri", out var uProp) ? uProp.GetString() : null;
            var cid = postObj.TryGetProperty("cid", out var cProp) ? cProp.GetString() : null;
            var tid = uri?.Split('/').Last() ?? Guid.NewGuid().ToString();

            // Extract tags from facets into flat list
            var tags = facets.SelectMany(f => f.Features).Where(feat => feat.Type.EndsWith("#tag") && !string.IsNullOrEmpty(feat.Tag)).Select(feat => feat.Tag!).Distinct().ToList();

            var postDto = new PostDto
            {
                Id = Guid.NewGuid(),
                Tid = tid,
                Uri = uri,
                Cid = cid,
                Content = text,
                Facets = facets,
                Tags = tags,
                CreatedAt = createdAt,
                EditedAt = editedAt,
                Author = authorDto,
                LikesCount = likeCount,
                RepostsCount = repostCount,
                RepliesCount = replyCount,
                QuotesCount = quoteCount,
                IsLiked = isLiked,
                IsReposted = isReposted,
                Viewer = new PostViewerDto
                {
                    Like = likeUri,
                    Repost = repostUri
                }
            };

            if (postObj.TryGetProperty("labels", out var pLabels) && pLabels.ValueKind == JsonValueKind.Array)
            {
                foreach (var lab in pLabels.EnumerateArray())
                    if (lab.TryGetProperty("val", out var val)) postDto.Labels.Add(val.GetString()?.ToLower() ?? "");
            }

            // Priority 1: Hydrated top-level 'embed' (used by postView)
            if (postObj.TryGetProperty("embed", out var postEmbed))
            {
                MapEmbedToDto(postDto, postEmbed);
            }
            // Priority 2: Hydrated top-level 'embeds' array (used by viewRecord for quotes)
            else if (postObj.TryGetProperty("embeds", out var embedsArr) && embedsArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in embedsArr.EnumerateArray())
                {
                    MapEmbedToDto(postDto, e);
                    break; // only process first embed for now
                }
            }
            // Priority 3: Fallback to raw record 'embed' (contains raw blobs, no URLs usually)
            else if (recordObj.TryGetProperty("embed", out var recEmbed))
            {
                MapEmbedToDto(postDto, recEmbed);
            }

            TryApplyOpThreadMetadata(postDto, postObj);

            return postDto;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to map post object: {Err}", ex.Message);
            return null;
        }
    }

    private static DateTime? TryExtractEditedAt(JsonElement postObj, JsonElement recordObj)
    {
        if (postObj.ValueKind == JsonValueKind.Object &&
            postObj.TryGetProperty("editedAt", out var pe) &&
            pe.ValueKind == JsonValueKind.String &&
            DateTime.TryParse(pe.GetString(), out var pdt))
        {
            return pdt.ToUniversalTime();
        }
        if (recordObj.ValueKind == JsonValueKind.Object &&
            recordObj.TryGetProperty("editedAt", out var re) &&
            re.ValueKind == JsonValueKind.String &&
            DateTime.TryParse(re.GetString(), out var rdt))
        {
            return rdt.ToUniversalTime();
        }
        return null;
    }

    public async Task<List<PostVersionDto>> GetPostVersionsAsync(string? uri, Guid? postId, Guid? viewerId)
    {
        // 1. Try local DB first if postId provided or URI matches a local post
        Post? localPost = null;
        if (postId.HasValue && postId.Value != Guid.Empty)
        {
            localPost = await _unitOfWork.Posts.Query()
                .AsNoTracking()
                .Include(p => p.PostMedia)
                .FirstOrDefaultAsync(p => p.Id == postId.Value);
        }
        else if (!string.IsNullOrWhiteSpace(uri))
        {
            var normalized = NormalizeUri(uri);
            var tid = normalized.Split('/').LastOrDefault();
            localPost = await _unitOfWork.Posts.Query()
                .AsNoTracking()
                .Include(p => p.PostMedia)
                .FirstOrDefaultAsync(p => p.Uri == normalized || (tid != null && p.Tid == tid));
        }

        if (localPost != null)
        {
            var dbVersions = await _unitOfWork.PostVersions.Query()
                .AsNoTracking()
                .Where(v => v.PostId == localPost.Id)
                .OrderByDescending(v => v.VersionNumber)
                .ToListAsync();

            if (dbVersions.Count > 0)
            {
                var currentAltTexts = (localPost.PostMedia ?? Enumerable.Empty<PostMedium>())
                    .Where(m => m.Type == "image")
                    .OrderBy(m => m.Position ?? 0)
                    .Select(m => m.AltText ?? "")
                    .ToList();

                var results = new List<PostVersionDto>
                {
                    new PostVersionDto
                    {
                        VersionNumber = dbVersions.Max(v => v.VersionNumber) + 1,
                        Content = localPost.Content,
                        Facets = string.IsNullOrEmpty(localPost.FacetsJson)
                            ? new List<FacetDto>()
                            : System.Text.Json.JsonSerializer.Deserialize<List<FacetDto>>(localPost.FacetsJson, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new List<FacetDto>(),
                        AltTexts = currentAltTexts,
                        CreatedAt = (localPost.EditedAt ?? localPost.CreatedAt).HasValue
                            ? DateTime.SpecifyKind((localPost.EditedAt ?? localPost.CreatedAt)!.Value, DateTimeKind.Utc)
                            : null,
                        IsCurrent = true,
                        Cid = localPost.Cid
                    }
                };

                foreach (var v in dbVersions)
                {
                    results.Add(new PostVersionDto
                    {
                        VersionNumber = v.VersionNumber,
                        Content = v.Content,
                        Facets = string.IsNullOrEmpty(v.FacetsJson)
                            ? new List<FacetDto>()
                            : System.Text.Json.JsonSerializer.Deserialize<List<FacetDto>>(v.FacetsJson, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new List<FacetDto>(),
                        AltTexts = string.IsNullOrEmpty(v.AltTextsJson)
                            ? new List<string>()
                            : System.Text.Json.JsonSerializer.Deserialize<List<string>>(v.AltTextsJson) ?? new List<string>(),
                        CreatedAt = DateTime.SpecifyKind(v.CreatedAt, DateTimeKind.Utc),
                        IsCurrent = false,
                        Cid = v.Cid
                    });
                }

                return results;
            }
        }

        // 2. Fallback: proxy ATProto app.bsky.feed.getPostVersions for remote Bluesky posts
        var targetUri = !string.IsNullOrWhiteSpace(uri) ? NormalizeUri(uri) : localPost?.Uri;
        if (!string.IsNullOrWhiteSpace(targetUri) && targetUri.StartsWith("at://", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                string? token = null;
                if (viewerId.HasValue && viewerId.Value != Guid.Empty)
                {
                    token = await _userService.GetOrRefreshBlueskyTokenAsync(viewerId.Value);
                }

                var res = await _xrpcProxy.ProxyRequestAsync(
                    did: !string.IsNullOrEmpty(token) ? "https://api.bsky.app" : "public.api.bsky.app",
                    nsid: "app.bsky.feed.getPostVersions",
                    queryParams: new[] { new KeyValuePair<string, string?>("uri", targetUri) },
                    token: token,
                    method: "GET"
                );

                if (!res.Success && !string.IsNullOrEmpty(token))
                {
                    res = await _xrpcProxy.ProxyRequestAsync(
                        did: "public.api.bsky.app",
                        nsid: "app.bsky.feed.getPostVersions",
                        queryParams: new[] { new KeyValuePair<string, string?>("uri", targetUri) },
                        token: null,
                        method: "GET"
                    );
                }

                if (res.Success && !string.IsNullOrWhiteSpace(res.Content))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(res.Content);
                    JsonElement arr = default;
                    bool found = (doc.RootElement.TryGetProperty("versions", out arr) && arr.ValueKind == JsonValueKind.Array) ||
                                 (doc.RootElement.TryGetProperty("posts", out arr) && arr.ValueKind == JsonValueKind.Array);

                    if (found)
                    {
                        var remoteVersions = new List<PostVersionDto>();
                        int idx = 0;
                        int total = arr.GetArrayLength();
                        foreach (var el in arr.EnumerateArray())
                        {
                            var rec = el.TryGetProperty("record", out var recProp) && recProp.ValueKind == JsonValueKind.Object ? recProp : el;
                            var text = rec.TryGetProperty("text", out var txt) ? txt.GetString() : "";
                            var cid = el.TryGetProperty("cid", out var cProp) ? cProp.GetString() : null;
                            DateTime? ts = TryExtractEditedAt(el, rec);
                            if (!ts.HasValue && rec.TryGetProperty("createdAt", out var ca) && DateTime.TryParse(ca.GetString(), out var cdt))
                            {
                                ts = cdt.ToUniversalTime();
                            }

                            var alts = new List<string>();
                            if (el.TryGetProperty("embed", out var emb) && emb.TryGetProperty("images", out var eImgs) && eImgs.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var img in eImgs.EnumerateArray())
                                    alts.Add(img.TryGetProperty("alt", out var a) ? a.GetString() ?? "" : "");
                            }

                            remoteVersions.Add(new PostVersionDto
                            {
                                VersionNumber = total - idx,
                                Content = text,
                                AltTexts = alts,
                                CreatedAt = ts,
                                IsCurrent = idx == 0,
                                Cid = cid
                            });
                            idx++;
                        }
                        if (remoteVersions.Count > 0) return remoteVersions;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning("[GetPostVersionsAsync] Remote proxy failed for {Uri}: {Err}", targetUri, ex.Message);
            }
        }

        return new List<PostVersionDto>();
    }

    private static void TryApplyOpThreadMetadata(PostDto dto, JsonElement sourceObj)
    {
        if (sourceObj.ValueKind != JsonValueKind.Object) return;

        if (sourceObj.TryGetProperty("opThreadPostIndex", out var idxProp) && idxProp.ValueKind == JsonValueKind.Number && idxProp.TryGetInt32(out var idx))
        {
            dto.OpThreadPostIndex = idx;
        }
        if (sourceObj.TryGetProperty("opThreadPostCount", out var cntProp) && cntProp.ValueKind == JsonValueKind.Number && cntProp.TryGetInt32(out var cnt))
        {
            dto.OpThreadPostCount = cnt;
        }

        if ((dto.OpThreadPostIndex == null || dto.OpThreadPostCount == null) &&
            sourceObj.TryGetProperty("threadContext", out var ctxObj) &&
            ctxObj.ValueKind == JsonValueKind.Object)
        {
            if (dto.OpThreadPostIndex == null &&
                ctxObj.TryGetProperty("opThreadPostIndex", out var cIdx) &&
                cIdx.ValueKind == JsonValueKind.Number &&
                cIdx.TryGetInt32(out var cIdxVal))
            {
                dto.OpThreadPostIndex = cIdxVal;
            }
            if (dto.OpThreadPostCount == null &&
                ctxObj.TryGetProperty("opThreadPostCount", out var cCnt) &&
                cCnt.ValueKind == JsonValueKind.Number &&
                cCnt.TryGetInt32(out var cCntVal))
            {
                dto.OpThreadPostCount = cCntVal;
            }
        }
    }

    public async Task<IEnumerable<PostDto>> SearchPostsRemoteAsync(string query, string? token, int skip = 0, int take = 20, string? author = null, string? since = null, string? until = null, string? lang = null, string? domain = null, string? sort = null, bool? hasImages = null, bool? hasVideo = null, bool? hasLinks = null, CancellationToken ct = default)
    {
        try
        {
            using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            httpClient.DefaultRequestHeaders.Add("User-Agent", "BSkyClone/1.0");
            
            if (!string.IsNullOrEmpty(token))
            {
                httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            }
            
            var baseUrl = string.IsNullOrEmpty(token) ? "https://public.api.bsky.app" : "https://api.bsky.app";
            string? cursor = null;
            var results = new List<PostDto>();
            int fetchedSoFar = 0;
            int maxDepth = 100;

            // Build AT Protocol search syntax operators appended to the query string
            var q = new System.Text.StringBuilder(query.Trim());
            if (!string.IsNullOrWhiteSpace(author))
                q.Append($" from:{author.TrimStart('@')}");
            if (!string.IsNullOrWhiteSpace(since))
                q.Append($" since:{since}");
            if (!string.IsNullOrWhiteSpace(until))
                q.Append($" until:{until}");
            if (!string.IsNullOrWhiteSpace(lang))
                q.Append($" lang:{lang}");
            if (!string.IsNullOrWhiteSpace(domain))
                q.Append($" domain:{domain}");
            if (hasImages == true)
                q.Append(" has:images");
            if (hasVideo == true)
                q.Append(" has:video");
            if (hasLinks == true)
                q.Append(" has:links");

            var finalQuery = q.ToString().Trim();
            var sortParam = !string.IsNullOrEmpty(sort) ? sort : "top";

            // Loop to handle skip/take via cursors
            while (fetchedSoFar < maxDepth && results.Count < take)
            {
                int limit = Math.Max(take, 25);
                var url = $"{baseUrl}/xrpc/app.bsky.feed.searchPosts?q={Uri.EscapeDataString(finalQuery)}&limit={limit}&sort={sortParam}";
                if (!string.IsNullOrEmpty(cursor)) url += $"&cursor={Uri.EscapeDataString(cursor)}";

                var response = await httpClient.GetAsync(url);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("[SearchPostsRemoteAsync] fetch failed: {StatusCode} at depth {Depth}", response.StatusCode, fetchedSoFar);
                    break;
                }

                var responseBody = await System.Text.Json.JsonSerializer.DeserializeAsync<System.Text.Json.JsonElement>(await response.Content.ReadAsStreamAsync());
                
                if (responseBody.TryGetProperty("posts", out var postsArray))
                {
                    var pagePosts = postsArray.EnumerateArray().ToList();
                    if (pagePosts.Count == 0) break;

                    foreach (var postObj in pagePosts)
                    {
                        var dto = MapBlueskyPost(postObj);
                        if (dto != null && PassesSearchFilters(dto, finalQuery))
                        {
                            if (fetchedSoFar >= skip && results.Count < take)
                            {
                                results.Add(dto);
                            }
                            fetchedSoFar++;
                        }
                    }

                    if (responseBody.TryGetProperty("cursor", out var cursorProp))
                    {
                        cursor = cursorProp.GetString();
                        if (string.IsNullOrEmpty(cursor)) break;
                    }
                    else
                    {
                        break;
                    }
                }
                else
                {
                    break;
                }
            }

            return results;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[SearchPostsRemoteAsync] Error searching for {Query}", query);
            return new List<PostDto>();
        }
    }

    private static bool PassesSearchFilters(PostDto post, string rawQuery)
    {
        if (post == null || string.IsNullOrWhiteSpace(rawQuery)) return true;

        var authorHandle = post.Author?.Handle?.Trim().TrimStart('@').ToLowerInvariant() ?? "";
        var authorDid = post.Author?.Did?.Trim().ToLowerInvariant() ?? "";
        var postContent = post.Content?.ToLowerInvariant() ?? "";

        // Parse operators handling quoted phrases vs space-separated tokens
        var matches = System.Text.RegularExpressions.Regex.Matches(rawQuery, @"(?:\x22[^\x22]+\x22|\S+)");

        foreach (System.Text.RegularExpressions.Match match in matches)
        {
            var token = match.Value.Trim();
            if (string.IsNullOrEmpty(token)) continue;

            // 1. Excluded Author (-from:handle)
            if (token.StartsWith("-from:", StringComparison.OrdinalIgnoreCase))
            {
                var excludedAuthor = token.Substring(6).Trim().TrimStart('@').ToLowerInvariant();
                if (!string.IsNullOrEmpty(excludedAuthor))
                {
                    if (authorHandle.Equals(excludedAuthor, StringComparison.OrdinalIgnoreCase) ||
                        authorHandle.EndsWith("." + excludedAuthor, StringComparison.OrdinalIgnoreCase) ||
                        authorDid.Equals(excludedAuthor, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
            }
            // 2. Included Author (from:handle)
            else if (token.StartsWith("from:", StringComparison.OrdinalIgnoreCase))
            {
                var targetAuthor = token.Substring(5).Trim().TrimStart('@').ToLowerInvariant();
                if (!string.IsNullOrEmpty(targetAuthor))
                {
                    if (!authorHandle.Equals(targetAuthor, StringComparison.OrdinalIgnoreCase) &&
                        !authorHandle.EndsWith("." + targetAuthor, StringComparison.OrdinalIgnoreCase) &&
                        !authorDid.Equals(targetAuthor, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
            }
            // 3. Excluded Domain (-domain:domain)
            else if (token.StartsWith("-domain:", StringComparison.OrdinalIgnoreCase))
            {
                var excludedDomain = token.Substring(8).Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(excludedDomain))
                {
                    if (postContent.Contains(excludedDomain)) return false;
                }
            }
            // 4. Included Domain (domain:domain)
            else if (token.StartsWith("domain:", StringComparison.OrdinalIgnoreCase))
            {
                var targetDomain = token.Substring(7).Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(targetDomain))
                {
                    if (!postContent.Contains(targetDomain)) return false;
                }
            }
            // 5. Excluded Word (-word)
            else if (token.StartsWith("-") && token.Length > 1 && !token.StartsWith("-from:") && !token.StartsWith("-domain:") && !token.StartsWith("-to:"))
            {
                var excludedWord = token.Substring(1).Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(excludedWord) && postContent.Contains(excludedWord))
                {
                    return false;
                }
            }
            // 6. Exact Phrase ("phrase")
            else if (token.StartsWith("\"") && token.EndsWith("\"") && token.Length > 2)
            {
                var phrase = token.Substring(1, token.Length - 2).Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(phrase) && !postContent.Contains(phrase))
                {
                    return false;
                }
            }
        }

        return true;
    }

    public async Task<List<PostDto>> EnrichAndFilterPostsAsync(List<PostDto> posts, Guid viewerId, string? token = null, bool isTimeline = false, bool forceDropHidden = true, bool bypassRemoteCache = false, bool skipDeepResolution = false, CancellationToken ct = default)
    {
        try
        {
            if (!posts.Any()) 
            {
                return posts;
            }

            if (!skipDeepResolution)
            {
                token ??= viewerId != Guid.Empty ? await _userService.GetOrRefreshBlueskyTokenAsync(viewerId) : null;
            }
            
            using var ctsTotal = new CancellationTokenSource(TimeSpan.FromSeconds(8)); // Reduced to 8s for snappier response
            _logger.LogInformation("[EnrichAndFilterPostsAsync] Start: PostsCount={Count}, ViewerId={ViewerId}, HasToken={HasToken}", 
                posts.Count, viewerId, !string.IsNullOrEmpty(token));
            var postIds = new HashSet<Guid>();
            var postUris = new HashSet<string>();
            var postRkeys = new HashSet<string>();

            void CollectIdentifiersRecursive(PostDto? p)
            {
                if (p == null) return;
                if (p.Id != Guid.Empty) postIds.Add(p.Id);
                if (!string.IsNullOrEmpty(p.Uri)) 
                {
                    var uriLower = p.Uri.ToLower();
                    postUris.Add(uriLower);
                    var rkey = uriLower.Split('/').LastOrDefault();
                    if (!string.IsNullOrEmpty(rkey)) postRkeys.Add(rkey);
                }
                
                if (p.ParentPost != null) CollectIdentifiersRecursive(p.ParentPost);
                if (p.QuotePost != null) CollectIdentifiersRecursive(p.QuotePost);
                if (p.RootPost != null) CollectIdentifiersRecursive(p.RootPost);
            }

            foreach (var p in posts) CollectIdentifiersRecursive(p);

            // [NEW] Batch-sync local IDs and soft-deletion status for remote/synced posts to ensure matching/filtering works correctly.
            // Seek by Tid (nvarchar(20) unique index) first to avoid scanning Posts.Uri, with Uri fallback only for non-TID items.
            var postUrisForSync = postUris.ToList();
            var syncRkeys = postRkeys.Where(rk => rk.Length <= 20).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (postUrisForSync.Any())
            {
                var localPostsInfo = syncRkeys.Any()
                    ? await _unitOfWork.Posts.Query()
                        .AsNoTracking()
                        .Where(p => syncRkeys.Contains(p.Tid))
                        .Select(p => new { Uri = (p.Uri ?? "").ToLower(), p.Tid, p.Id, IsDeleted = p.IsDeleted == true })
                        .ToListAsync(ctsTotal.Token)
                    : new();

                var nonTidUris = postUrisForSync
                    .Where(u => {
                        var rk = u.Split('/').LastOrDefault();
                        return string.IsNullOrEmpty(rk) || rk.Length > 20;
                    })
                    .ToList();
                if (nonTidUris.Any())
                {
                    var fallbackPostsInfo = await _unitOfWork.Posts.Query()
                        .AsNoTracking()
                        .Where(p => p.Uri != null && nonTidUris.Contains(p.Uri))
                        .Select(p => new { Uri = (p.Uri ?? "").ToLower(), p.Tid, p.Id, IsDeleted = p.IsDeleted == true })
                        .ToListAsync(ctsTotal.Token);
                    localPostsInfo.AddRange(fallbackPostsInfo);
                }

                var uriToIdMap = localPostsInfo
                    .Where(x => !string.IsNullOrEmpty(x.Uri))
                    .GroupBy(x => x.Uri)
                    .ToDictionary(g => g.Key, g => g.First().Id);
                var tidToIdMap = localPostsInfo
                    .Where(x => !string.IsNullOrEmpty(x.Tid))
                    .GroupBy(x => x.Tid, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
                var deletedLocalUris = localPostsInfo.Where(x => x.IsDeleted && !string.IsNullOrEmpty(x.Uri)).Select(x => x.Uri).ToHashSet();
                var deletedLocalTids = localPostsInfo.Where(x => x.IsDeleted && !string.IsNullOrEmpty(x.Tid)).Select(x => x.Tid).ToHashSet(StringComparer.OrdinalIgnoreCase);

                void SyncDatabaseStateRecursive(PostDto? p)
                {
                    if (p == null) return;
                    if (p.Uri != null)
                    {
                        var uriLower = p.Uri.ToLower();
                        var rkeyPart = uriLower.Split('/').LastOrDefault();
                        if (uriToIdMap.TryGetValue(uriLower, out var localId) ||
                            (!string.IsNullOrEmpty(rkeyPart) && tidToIdMap.TryGetValue(rkeyPart, out localId)))
                        {
                            p.Id = localId;
                        }
                        if (deletedLocalUris.Contains(uriLower) ||
                            (!string.IsNullOrEmpty(rkeyPart) && deletedLocalTids.Contains(rkeyPart)))
                        {
                            p.IsDeleted = true;
                        }
                    }
                    if (p.ParentPost != null) SyncDatabaseStateRecursive(p.ParentPost);
                    if (p.QuotePost != null) SyncDatabaseStateRecursive(p.QuotePost);
                    if (p.RootPost != null) SyncDatabaseStateRecursive(p.RootPost);
                }

                foreach (var p in posts) SyncDatabaseStateRecursive(p);
            }

            // [PHASE 2] Synchronize Author.Id with local database IDs to ensure relationship lookups match correctly.
            // MapBlueskyPost assigns random GUIDs; we must replace them with DB IDs if the user exists locally.
            var allAuthorDids = posts.SelectMany(p => new[] { p.Author?.Did, p.ParentPost?.Author?.Did, p.QuotePost?.Author?.Did, p.QuotePost?.ParentPost?.Author?.Did })
                .Where(d => !string.IsNullOrEmpty(d))
                .Distinct()
                .ToList();

            if (allAuthorDids.Any())
            {
                var didToIdMap = await _unitOfWork.Users.Query()
                    .AsNoTracking()
                    .Where(u => allAuthorDids.Contains(u.Did))
                    .Select(u => new { u.Did, u.Id })
                    .ToDictionaryAsync(x => x.Did, x => x.Id, ctsTotal.Token);

                void SyncAuthorIdRecursive(PostDto? p)
                {
                    if (p == null) return;
                    if (p.Author != null && !string.IsNullOrEmpty(p.Author.Did) && didToIdMap.TryGetValue(p.Author.Did, out var authorId))
                    {
                        p.Author.Id = authorId;
                    }
                    if (p.ParentPost != null) SyncAuthorIdRecursive(p.ParentPost);
                    if (p.QuotePost != null) SyncAuthorIdRecursive(p.QuotePost);
                }

                foreach (var p in posts) SyncAuthorIdRecursive(p);
            }

            var postIdsList = posts.Select(p => p.Id).Where(id => id != Guid.Empty).Distinct().ToList();
            var postByIdMap = posts.Where(p => p.Id != Guid.Empty).GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First());
            var postUrisList = posts.Where(p => !string.IsNullOrEmpty(p.Uri)).Select(p => p.Uri!.ToLower()).ToList();
            var postRkeysList = postRkeys.Distinct().ToList();

            // [NEW] Fetch labels for posts and authors from local DB first
            var activeLabels = new Dictionary<string, List<string>>();
            var labelUris = posts.Select(p => p.Uri).Where(u => !string.IsNullOrEmpty(u)).ToList();
            var authorDids = posts.Select(p => p.Author?.Did).Where(d => !string.IsNullOrEmpty(d)).ToList();
            var quotePostUris = posts.Select(p => p.QuotePost?.Uri).Where(u => !string.IsNullOrEmpty(u)).ToList();
            var quoteAuthorDids = posts.Select(p => p.QuotePost?.Author?.Did).Where(d => !string.IsNullOrEmpty(d)).ToList();
            var allSubjectUris = labelUris.Concat(authorDids!).Concat(quotePostUris!).Concat(quoteAuthorDids!).Distinct().ToList();

            if (allSubjectUris.Any())
            {
                var labels = await _unitOfWork.Labels.Query()
                    .AsNoTracking()
                    .Where(l => allSubjectUris.Contains(l.Uri) && !l.Neg)
                    .ToListAsync(ctsTotal.Token);
                
                activeLabels = labels.GroupBy(l => l.Uri)
                    .ToDictionary(g => g.Key, g => g.Select(l => l.Val.ToLower()).ToList());
            }

            // [NEW] Merge labels already present in PostDtos (mapped from initial JSON)
            foreach (var p in posts)
            {
                if (p.Labels.Any() && !string.IsNullOrEmpty(p.Uri))
                    activeLabels[p.Uri] = activeLabels.ContainsKey(p.Uri) ? activeLabels[p.Uri].Concat(p.Labels).Distinct().ToList() : p.Labels;
                
                if (p.Author != null && p.Author.Labels.Any() && !string.IsNullOrEmpty(p.Author.Did))
                    activeLabels[p.Author.Did] = activeLabels.ContainsKey(p.Author.Did) ? activeLabels[p.Author.Did].Concat(p.Author.Labels).Distinct().ToList() : p.Author.Labels;

                if (p.QuotePost != null && p.QuotePost.Labels.Any() && !string.IsNullOrEmpty(p.QuotePost.Uri))
                    activeLabels[p.QuotePost.Uri] = activeLabels.ContainsKey(p.QuotePost.Uri) ? activeLabels[p.QuotePost.Uri].Concat(p.QuotePost.Labels).Distinct().ToList() : p.QuotePost.Labels;

                if (p.QuotePost?.Author != null && p.QuotePost.Author.Labels.Any() && !string.IsNullOrEmpty(p.QuotePost.Author.Did))
                    activeLabels[p.QuotePost.Author.Did] = activeLabels.ContainsKey(p.QuotePost.Author.Did) ? activeLabels[p.QuotePost.Author.Did].Concat(p.QuotePost.Author.Labels).Distinct().ToList() : p.QuotePost.Author.Labels;
            }

            // Batch fetch remote interactions from AppView
            var remoteUris = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var canonicalToRaw = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

            void RegisterUri(string rawUri, string? did, string? rkey)
            {
                if (string.IsNullOrEmpty(rawUri)) return;
                
                bool isLocal = rawUri.Contains(_localDomain) || 
                               rawUri.StartsWith("at://local/") || 
                               (!string.IsNullOrEmpty(did) && did.StartsWith("did:local:"));

                // Track raw URI if it's potentially remote
                if (!isLocal)
                {
                    remoteUris.Add(rawUri);
                }

                // Track canonical DID-based URI
                if (!isLocal && !string.IsNullOrEmpty(did) && !string.IsNullOrEmpty(rkey))
                {
                    var canonical = $"at://{did}/app.bsky.feed.post/{rkey}";
                    remoteUris.Add(canonical);
                    
                    if (!canonicalToRaw.ContainsKey(canonical)) canonicalToRaw[canonical] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    canonicalToRaw[canonical].Add(rawUri);
                }
            }

            foreach (var p in posts)
            {
                RegisterUri(p.Uri ?? "", p.Author?.Did, p.Tid);
                if (p.ParentPost != null) RegisterUri(p.ParentPost.Uri ?? "", p.ParentPost.Author?.Did, p.ParentPost.Tid);
                if (p.QuotePost != null) RegisterUri(p.QuotePost.Uri ?? "", p.QuotePost.Author?.Did, p.QuotePost.Tid);
            }
            var remoteUrisList = remoteUris.ToList();

            var remoteInteractionCache = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            // PERFORMANCE: Refresh remote interaction counts from AppView.
            // [OPTIMIZATION] Strictly skip this during startup or if skipDeepResolution is true.
            // This is the major bottleneck (~8s) during initial timeline hydration.
            if (remoteUrisList.Any() && !skipDeepResolution)
            {
                var cachedInteractions = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                var missingUris = new List<string>();

                var userCacheTag = !string.IsNullOrEmpty(token) && viewerId != Guid.Empty ? viewerId.ToString() : "anon";
                
                // 1. Parallel Cache Check (Individual)
                var cacheCheckTasks = remoteUrisList.Select(async uri =>
                {
                    var individualCacheKey = $"appview:v2:{userCacheTag}:{uri}";
                    var cachedJson = !bypassRemoteCache ? await _cacheService.GetAsync<string>(individualCacheKey) : null;
                    return new { uri, cachedJson };
                });
                
                var cacheResults = await Task.WhenAll(cacheCheckTasks);
                foreach (var res in cacheResults)
                {
                    if (!string.IsNullOrEmpty(res.cachedJson))
                    {
                        try {
                            var doc = JsonDocument.Parse(res.cachedJson);
                            cachedInteractions[res.uri] = doc.RootElement.Clone();
                        } catch { missingUris.Add(res.uri); }
                    }
                    else { missingUris.Add(res.uri); }
                }

                if (missingUris.Any())
                {
                    _logger.LogInformation("[EnrichAndFilterPostsAsync] Fetching {Count}/{Total} remote interactions from AppView.", missingUris.Count, remoteUrisList.Count);
                    var chunks = missingUris.Chunk(25).ToArray();
                    var tasks = chunks.Select(async chunk =>
                    {
                        try {
                            using var chunkClient = _httpClientFactory.CreateClient();
                            chunkClient.Timeout = TimeSpan.FromSeconds(8);
                            chunkClient.DefaultRequestHeaders.Add("User-Agent", "BSkyClone-Backend");
                            if (!string.IsNullOrEmpty(token))
                                chunkClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

                            var queryStr = string.Join("&", chunk.Select(u => $"uris={Uri.EscapeDataString(u)}"));
                            var baseUrl = !string.IsNullOrEmpty(token) ? "https://api.bsky.app" : "https://public.api.bsky.app";
                            
                            var response = await chunkClient.GetAsync($"{baseUrl}/xrpc/app.bsky.feed.getPosts?{queryStr}", ctsTotal.Token);
                            if (!response.IsSuccessStatusCode && !string.IsNullOrEmpty(token))
                            {
                                response = await chunkClient.GetAsync($"https://public.api.bsky.app/xrpc/app.bsky.feed.getPosts?{queryStr}", ctsTotal.Token);
                            }

                            if (response.IsSuccessStatusCode)
                            {
                                return await response.Content.ReadAsStringAsync();
                            }
                        } catch { }
                        return null;
                    });

                    var results = await Task.WhenAll(tasks);
                    foreach (var rawJson in results)
                    {
                        if (string.IsNullOrEmpty(rawJson)) continue;
                        using var doc = JsonDocument.Parse(rawJson);
                        if (doc.RootElement.TryGetProperty("posts", out var remotePostsList))
                        {
                            foreach (var rp in remotePostsList.EnumerateArray())
                            {
                                if (rp.TryGetProperty("uri", out var uriProp))
                                {
                                    var uri = uriProp.GetString();
                                    if (uri != null)
                                    {
                                        var cloned = rp.Clone();
                                        cachedInteractions[uri] = cloned;
                                        // Cache individually for 3 minutes per user
                                        await _cacheService.SetAsync($"appview:v2:{userCacheTag}:{uri}", cloned.ToString(), TimeSpan.FromMinutes(3));
                                    }
                                }
                            }
                        }
                    }
                }
                
                // 2. Refresh authoritative CID and track mapped posts
                foreach (var kvp in cachedInteractions)
                {
                    var uri = kvp.Key;
                    var rp = kvp.Value;
                    var uriLower = uri.ToLower();
                    remoteInteractionCache[uriLower] = rp.Clone();

                    // Refresh authoritative CID for remote posts
                    if (rp.TryGetProperty("cid", out var authoritativeCid))
                    {
                        var cidVal = authoritativeCid.GetString();
                        if (cidVal != null)
                        {
                            if (canonicalToRaw.TryGetValue(uriLower, out var rawUris))
                            {
                                foreach (var raw in rawUris)
                                {
                                    remoteInteractionCache[raw.ToLower()] = rp.Clone();
                                    var target = posts.FirstOrDefault(p => (p.Uri != null && p.Uri.Equals(raw, StringComparison.OrdinalIgnoreCase)));
                                    if (target != null) target.Cid = cidVal;
                                }
                            }
                            else 
                            {
                                var target = posts.FirstOrDefault(p => p.Uri != null && p.Uri.Equals(uriLower, StringComparison.OrdinalIgnoreCase));
                                if (target != null) target.Cid = cidVal;
                            }
                        }
                    }

                    // 3. Extract Labels from the Remote Response
                    void AddToActiveLabels(string subject, JsonElement labProp)
                    {
                        if (labProp.ValueKind != JsonValueKind.Array) return;
                        var labels = new List<string>();
                        foreach (var lab in labProp.EnumerateArray())
                        {
                            if (lab.TryGetProperty("val", out var valProp)) labels.Add(valProp.GetString()?.ToLower() ?? "");
                        }
                        if (labels.Any())
                        {
                            if (activeLabels.ContainsKey(subject)) activeLabels[subject] = activeLabels[subject].Concat(labels).Distinct().ToList();
                            else activeLabels[subject] = labels;
                        }
                    }

                    if (rp.TryGetProperty("labels", out var pLabels)) AddToActiveLabels(uri, pLabels);
                    if (rp.TryGetProperty("author", out var authorProp) && authorProp.TryGetProperty("did", out var didProp))
                    {
                        var did = didProp.GetString();
                        if (did != null && authorProp.TryGetProperty("labels", out var aLabels)) AddToActiveLabels(did, aLabels);
                    }
                    if (rp.TryGetProperty("embed", out var embedProp))
                    {
                        if (embedProp.TryGetProperty("images", out var images) && images.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var img in images.EnumerateArray())
                            {
                                if (img.TryGetProperty("labels", out var imgLabels)) AddToActiveLabels(uri, imgLabels);
                            }
                        }
                        if (embedProp.TryGetProperty("external", out var external) && external.TryGetProperty("labels", out var extLabels)) AddToActiveLabels(uri, extLabels);
                    }
                }
            }

            // [NEW] Index remote cache by rkey for robust cross-URI lookups (DID vs Handle)
            var remotePostsByRkey = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in remoteInteractionCache)
            {
                var rk = kvp.Key.Split('/').LastOrDefault()?.ToLower();
                if (rk != null && !remotePostsByRkey.ContainsKey(rk)) 
                    remotePostsByRkey[rk] = kvp.Value;
            }

            // [PERFORMANCE] Parallelize ALL DB interaction and moderation lookups (approx 20 queries)
            // We use separate scopes because EF Core DbContext is not thread-safe.
            
            async Task<T> RunInParallel<T>(Func<IUnitOfWork, CancellationToken, Task<T>> queryFunc)
            {
                using var scope = _scopeFactory.CreateScope();
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                return await queryFunc(uow, ctsTotal.Token);
            }

            var followersTask = viewerId != Guid.Empty
                ? RunInParallel((uow, ct) => uow.Follows.Query().Where(f => f.FollowingId == viewerId).Select(f => f.FollowerId).ToListAsync(ct))
                : Task.FromResult(new List<Guid>());

            var likedItemsTask = (viewerId != Guid.Empty && postIdsList.Count > 0)
                ? RunInParallel(async (uow, ct) =>
                {
                    var rows = await uow.Likes.Query()
                        .AsNoTracking()
                        .Where(l => l.UserId == viewerId && postIdsList.Contains(l.PostId))
                        .Select(l => new { l.PostId, InteractionUri = l.Uri ?? "" })
                        .ToListAsync(ct);
                    return rows.Select(l =>
                    {
                        postByIdMap.TryGetValue(l.PostId, out var matched);
                        return new PostInteractionItem
                        {
                            PostId = l.PostId,
                            Uri = matched?.Uri,
                            SubjectTid = matched?.Tid,
                            InteractionUri = l.InteractionUri
                        };
                    }).ToList();
                })
                : Task.FromResult(new List<PostInteractionItem>());

            var repostItemsTask = (viewerId != Guid.Empty && postIdsList.Count > 0)
                ? RunInParallel(async (uow, ct) =>
                {
                    var rows = await uow.Reposts.Query()
                        .AsNoTracking()
                        .Where(r => r.UserId == viewerId && postIdsList.Contains(r.PostId))
                        .Select(r => new { r.PostId, InteractionUri = r.Uri ?? "" })
                        .ToListAsync(ct);
                    return rows.Select(r =>
                    {
                        postByIdMap.TryGetValue(r.PostId, out var matched);
                        return new PostInteractionItem
                        {
                            PostId = r.PostId,
                            Uri = matched?.Uri,
                            SubjectTid = matched?.Tid,
                            InteractionUri = r.InteractionUri
                        };
                    }).ToList();
                })
                : Task.FromResult(new List<PostInteractionItem>());

            var followingUrisTask = viewerId != Guid.Empty
                ? RunInParallel((uow, ct) => uow.Follows.Query().Where(f => f.FollowerId == viewerId).ToDictionaryAsync(f => f.FollowingId, f => f.Uri ?? "", ct))
                : Task.FromResult(new Dictionary<Guid, string>());

            var followListTask = viewerId != Guid.Empty
                ? RunInParallel((uow, ct) => uow.Follows.Query()
                    .Where(f => f.FollowerId == viewerId)
                    .Join(uow.Users.Query(), f => f.FollowingId, u => u.Id, (f, u) => new DidUriItem { Did = u.Did, Uri = f.Uri })
                    .Where(x => !string.IsNullOrEmpty(x.Did))
                    .ToListAsync(ct))
                : Task.FromResult(new List<DidUriItem>());

            var mutedWordsTask = viewerId != Guid.Empty
                ? RunInParallel((uow, ct) => uow.MutedWords.Query().Where(w => w.UserId == viewerId).ToListAsync(ct))
                : Task.FromResult(new List<MutedWord>());

            var mutedAccountsTask = viewerId != Guid.Empty
                ? RunInParallel((uow, ct) => uow.Mutes.GetMutedAccountsAsync(viewerId))
                : Task.FromResult(new List<MutedAccount>());

            var blockedUserIdsTask = viewerId != Guid.Empty
                ? RunInParallel((uow, ct) => uow.Blocks.GetBlockedUserIdsAsync(viewerId))
                : Task.FromResult(new List<Guid>());

            var blockedByUserIdsTask = viewerId != Guid.Empty
                ? RunInParallel((uow, ct) => uow.Blocks.Query().Where(b => b.BlockedUserId == viewerId).Select(b => b.UserId).ToListAsync(ct))
                : Task.FromResult(new List<Guid>());

            var hiddenRepostUserIdsTask = viewerId != Guid.Empty
                ? RunInParallel((uow, ct) => uow.HiddenRepostAccounts.Query().Where(h => h.UserId == viewerId).Select(h => h.TargetUserId).ToListAsync(ct))
                : Task.FromResult(new List<Guid>());

            var subModListsTask = viewerId != Guid.Empty
                ? RunInParallel((uow, ct) => uow.UserListSubscriptions.Query()
                    .Where(uls => uls.UserId == viewerId)
                    .Join(uow.Lists.Query(), uls => uls.ListId, l => l.Id, (uls, l) => new { l.Id, l.Purpose })
                    .Where(x => x.Purpose == "app.bsky.graph.defs#modlist" || x.Purpose == "mod")
                    .Select(x => x.Id)
                    .ToListAsync(ct))
                : Task.FromResult(new List<Guid>());

            var bookmarksTask = (viewerId != Guid.Empty && postIdsList.Count > 0)
                ? RunInParallel(async (uow, ct) =>
                {
                    var rows = await uow.Bookmarks.Query()
                        .AsNoTracking()
                        .Where(b => b.UserId == viewerId && postIdsList.Contains(b.PostId))
                        .Select(b => new { b.PostId, b.Tid })
                        .ToListAsync(ct);
                    return rows.Select(b =>
                    {
                        postByIdMap.TryGetValue(b.PostId, out var matched);
                        return new BookmarkItem
                        {
                            PostId = b.PostId,
                            Tid = matched?.Tid ?? b.Tid,
                            Uri = matched?.Uri
                        };
                    }).ToList();
                })
                : Task.FromResult(new List<BookmarkItem>());

            var blockingUrisTask = viewerId != Guid.Empty
                ? RunInParallel((uow, ct) => uow.Blocks.Query().AsNoTracking().Where(b => b.UserId == viewerId).ToDictionaryAsync(b => b.BlockedUserId, b => $"at://local/app.bsky.graph.block/{b.BlockedUserId}", ct))
                : Task.FromResult(new Dictionary<Guid, string>());

            var viewerUserTask = viewerId != Guid.Empty 
                ? RunInParallel((uow, ct) => uow.Users.GetByIdAsync(viewerId)) 
                : Task.FromResult((User?)null);

            var localLikesCountsTask = postIdsList.Count > 0
                ? RunInParallel((uow, ct) => uow.Likes.Query().AsNoTracking().Where(l => postIdsList.Contains(l.PostId)).GroupBy(l => l.PostId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct))
                : Task.FromResult(new Dictionary<Guid, int>());
            var localRepostsCountsTask = postIdsList.Count > 0
                ? RunInParallel((uow, ct) => uow.Reposts.Query().AsNoTracking().Where(r => postIdsList.Contains(r.PostId)).GroupBy(r => r.PostId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct))
                : Task.FromResult(new Dictionary<Guid, int>());
            var localBookmarksCountsTask = postIdsList.Count > 0
                ? RunInParallel((uow, ct) => uow.Bookmarks.Query().AsNoTracking().Where(b => postIdsList.Contains(b.PostId)).GroupBy(b => b.PostId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct))
                : Task.FromResult(new Dictionary<Guid, int>());
            var localRepliesCountsTask = postIdsList.Count > 0
                ? RunInParallel((uow, ct) => uow.Posts.Query().AsNoTracking().Where(p => p.ReplyToPostId != null && postIdsList.Contains(p.ReplyToPostId.Value)).GroupBy(p => p.ReplyToPostId).Select(g => new { Id = g.Key!.Value, Count = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count, ct))
                : Task.FromResult(new Dictionary<Guid, int>());
            var localQuotesCountsTask = postIdsList.Count > 0
                ? RunInParallel((uow, ct) => uow.Posts.Query().AsNoTracking().Where(p => p.QuotePostId != null && postIdsList.Contains(p.QuotePostId.Value)).GroupBy(p => p.QuotePostId).Select(g => new { Id = g.Key!.Value, Count = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count, ct))
                : Task.FromResult(new Dictionary<Guid, int>());
            var localViewCountsTask = postIdsList.Count > 0
                ? RunInParallel((uow, ct) => uow.Posts.Query().AsNoTracking().Where(p => postIdsList.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.ViewCount, ct))
                : Task.FromResult(new Dictionary<Guid, int>());

            var userSettingsTask = viewerId != Guid.Empty
                ? RunInParallel((uow, ct) => uow.UserSettings.Query().AsNoTracking().FirstOrDefaultAsync(s => s.UserId == viewerId, ct))
                : Task.FromResult((UserSetting?)null);

            await Task.WhenAll(
                followersTask, likedItemsTask, repostItemsTask, followingUrisTask, followListTask, 
                mutedWordsTask, mutedAccountsTask, blockedUserIdsTask, blockedByUserIdsTask, hiddenRepostUserIdsTask,
                subModListsTask, bookmarksTask, blockingUrisTask, viewerUserTask,
                localLikesCountsTask, localRepostsCountsTask, localBookmarksCountsTask, 
                localRepliesCountsTask, localQuotesCountsTask, localViewCountsTask, userSettingsTask
            );

            var usersFollowingViewerIds = await followersTask;
            var likedItems = await likedItemsTask;
            var repostItems = await repostItemsTask;
            var followingUris = await followingUrisTask;
            var followList = await followListTask;
            var mutedWords = await mutedWordsTask;
            var mutedAccounts = await mutedAccountsTask;
            var blockedUserIds = await blockedUserIdsTask;
            var blockedByUserIds = await blockedByUserIdsTask;
            var hiddenRepostUserIds = await hiddenRepostUserIdsTask;
            var subscribedModListIdRows = await subModListsTask;
            var queryResultBookmarks = await bookmarksTask;
            var blockingUris = await blockingUrisTask;
            var viewerUser = await viewerUserTask;
            var localLikesCounts = await localLikesCountsTask;
            var localRepostsCounts = await localRepostsCountsTask;
            var localBookmarksCounts = await localBookmarksCountsTask;
            var localRepliesCounts = await localRepliesCountsTask;
            var localQuotesCounts = await localQuotesCountsTask;
            var localViewCounts = await localViewCountsTask;
            var userSettings = await userSettingsTask;

            var localBookmarksCountsByUri = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            // Map followed DIDs
            var followedDidToUri = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var x in followList) followedDidToUri[x.Did ?? ""] = x.Uri ?? "";
            var followedDids = new HashSet<string>(followedDidToUri.Keys, StringComparer.OrdinalIgnoreCase);

            var mutedUserIds = mutedAccounts.Select(m => m.MutedUserId).ToList();

            var listMutedUserIds = new HashSet<Guid>();
            if (subscribedModListIdRows.Any())
            {
                listMutedUserIds = (await _unitOfWork.ListMembers.Query()
                    .Where(lm => subscribedModListIdRows.Contains(lm.ListId) && lm.Status == 1)
                    .Select(lm => lm.UserId)
                    .ToListAsync(ctsTotal.Token)).ToHashSet();
            }

            var likedPostUrisByUri = likedItems.Where(x => !string.IsNullOrEmpty(x.Uri)).ToDictionary(x => x.Uri!.ToLower(), x => x.InteractionUri);
            var likedPostUrisById = likedItems.GroupBy(x => x.PostId).ToDictionary(g => g.Key, g => g.First().InteractionUri);
            var rkeyToLikedUri = likedItems.Where(x => !string.IsNullOrEmpty(x.SubjectTid)).ToDictionary(x => x.SubjectTid!.ToLower(), x => x.InteractionUri);

            var repostPostUrisByUri = repostItems.Where(x => !string.IsNullOrEmpty(x.Uri)).ToDictionary(x => x.Uri!.ToLower(), x => x.InteractionUri);
            var repostPostUrisById = repostItems.GroupBy(x => x.PostId).ToDictionary(g => g.Key, g => g.First().InteractionUri);
            var rkeyToRepostUri = repostItems.Where(x => !string.IsNullOrEmpty(x.SubjectTid)).ToDictionary(x => x.SubjectTid!.ToLower(), x => x.InteractionUri);

            // Collect Bookmarks sets
            var bookmarkedIds = queryResultBookmarks.Where(b => b.PostId != Guid.Empty).Select(b => b.PostId).ToHashSet();
            var bookmarkedRkeys = queryResultBookmarks.Where(b => !string.IsNullOrEmpty(b.Tid)).Select(b => b.Tid!.ToLower()).ToHashSet();
            var bookmarkedUris = queryResultBookmarks.Where(b => !string.IsNullOrEmpty(b.Uri)).Select(b => b.Uri!.ToLower()).ToHashSet();

            var viewerHandle = viewerUser?.Handle?.ToLower();
            
            _logger.LogInformation("[PostService] EnrichAndFilterPostsAsync: Parallelized harvests completed. Input Count={InputCount}, ViewerId={ViewerId}", 
                posts.Count(), viewerId);

            _logger.LogInformation("[PostService] EnrichAndFilterPostsAsync: Input Count={InputCount}, ViewerId={ViewerId}, IsTimeline={IsTimeline}", posts.Count(), viewerId, isTimeline);
        // Pre-resolve all stub authors and posts in parallel to avoid N+1 network/DB calls inside the loop
        var stubAuthors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stubPosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Recursive stub collection helper
        void CollectStubs(PostDto p)
        {
            if (p == null) return;

            // Post is a stub if it has no content, no media, and no quote, but has a URI
            bool isPostStub = !string.IsNullOrEmpty(p.Uri) && p.Uri.StartsWith("at://") && 
                             (string.IsNullOrEmpty(p.Content) || p.Content == "[Remote interaction...]") && 
                             (p.Media == null || p.Media.Count == 0) && 
                             (p.ImageUrls == null || p.ImageUrls.Count == 0) &&
                             p.QuotePost == null;

            if (isPostStub) stubPosts.Add(p.Uri!);

            // [OPTIMIZATION] Avoid resolving if we already have the essentials from the initial AppView fetch.
            // Presence of Handle and DisplayName is usually enough for a good UI experience.
            if (p.Author != null)
            {
                bool isAuthorStub = (p.Author.Id == Guid.Empty || string.IsNullOrEmpty(p.Author.Handle) || p.Author.Did == p.Author.Handle) &&
                                   (string.IsNullOrEmpty(p.Author.DisplayName) || p.Author.DisplayName == p.Author.Did);

                if (isAuthorStub && !string.IsNullOrEmpty(p.Author.Did)) stubAuthors.Add(p.Author.Did);
            }

            if (p.ParentPost != null) CollectStubs(p.ParentPost);
            if (p.QuotePost != null) CollectStubs(p.QuotePost);
        }

        foreach (var p in posts)
        {
            CollectStubs(p);
        }
        _logger.LogWarning("[EnrichAndFilterPostsAsync] Collected {StubPostCount} stub posts and {StubAuthorCount} stub authors.", stubPosts.Count, stubAuthors.Count);

        var resolvedAuthors = new System.Collections.Concurrent.ConcurrentDictionary<string, User>(StringComparer.OrdinalIgnoreCase);
        var resolvedPosts = new System.Collections.Concurrent.ConcurrentDictionary<string, PostDto>(StringComparer.OrdinalIgnoreCase);
        
        var resolveTasks = new List<Task>();

        if (!skipDeepResolution)
        {
            // 1. [OPTIMIZATION] Batch Resolve Authors (getProfiles xrpc)
            if (stubAuthors.Any())
            {
                resolveTasks.Add(Task.Run(async () => {
                    await _resolutionSemaphore.WaitAsync();
                    try {
                        using var scope = _scopeFactory.CreateScope();
                        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                        var http = scope.ServiceProvider.GetRequiredService<IHttpClientFactory>();
                        
                        // We chunk authors in 25 for getProfiles
                        foreach (var chunk in stubAuthors.Chunk(25))
                        {
                            try {
                                var baseUrl = string.IsNullOrEmpty(token) ? "https://public.api.bsky.app" : "https://api.bsky.app";
                                var query = string.Join("&", chunk.Select(a => $"actors={Uri.EscapeDataString(a)}"));
                                using var client = http.CreateClient();
                                if (!string.IsNullOrEmpty(token)) client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                                
                                var resp = await client.GetAsync($"{baseUrl}/xrpc/app.bsky.actor.getProfiles?{query}");
                                if (resp.IsSuccessStatusCode)
                                {
                                    var content = await resp.Content.ReadAsStringAsync();
                                    using var doc = JsonDocument.Parse(content);
                                    if (doc.RootElement.TryGetProperty("profiles", out var profiles))
                                    {
                                        foreach (var prof in profiles.EnumerateArray())
                                        {
                                            var did = prof.GetProperty("did").GetString();
                                            if (did != null)
                                            {
                                                // Map to user (transient is fine)
                                                var mapped = MapBlueskyActor(prof);
                                                resolvedAuthors[did] = mapped;
                                            }
                                        }
                                    }
                                }
                            } catch (Exception ex) {
                                _logger.LogWarning(ex, "[EnrichAndFilterPostsAsync] Batch profile resolution failed for chunk.");
                            }
                        }
                    } finally {
                        _resolutionSemaphore.Release();
                    }
                }));
            }

            // 2. [OPTIMIZATION] Batch Resolve Posts (getPosts xrpc)
            if (stubPosts.Any())
            {
                resolveTasks.Add(Task.Run(async () => {
                    await _resolutionSemaphore.WaitAsync();
                    try {
                        using var scope = _scopeFactory.CreateScope();
                        var scopedPostService = (PostService)scope.ServiceProvider.GetRequiredService<IPostService>();
                        
                        // We already have batch fetch in phase 1 (remoteInteractionCache), 
                        // so here we just trigger the ingestion for each stub
                        // but we do it more efficiently by passing the cached interaction if available.
                        // [FIX] Parallelize post stub resolution. Previously sequential 'foreach' was causing 10s+ latency.
                        var stubIngestionTasks = stubPosts.Select(async uri =>
                        {
                            try {
                                var ingestedPost = await scopedPostService.IngestRemotePostAsync(uri);
                                if (ingestedPost != null) {
                                    resolvedPosts[uri] = MapToDto(ingestedPost);
                                }
                            } catch {}
                        });
                        await Task.WhenAll(stubIngestionTasks);
                    } finally {
                        _resolutionSemaphore.Release();
                    }
                }));
            }
        }
        else
        {
            _logger.LogInformation("[EnrichAndFilterPostsAsync] Skipping deep stub resolution for timeline speedup. StubAuthors={ACount}, StubPosts={PCount}", stubAuthors.Count, stubPosts.Count);
        }


        if (resolveTasks.Any())
        {
            // [OPTIMIZATION] Aggregate timeout for all stubs to prevent hanging the whole request.
            var timeoutTask = Task.Delay(TimeSpan.FromSeconds(10)); // Increased to 10s for VPS stability
            var completedTask = await Task.WhenAny(Task.WhenAll(resolveTasks), timeoutTask);
            if (completedTask == timeoutTask)
            {
                _logger.LogWarning("[EnrichAndFilterPostsAsync] Stub resolution timed out after 10s for {Count} authors/posts", stubAuthors.Count + stubPosts.Count);
            }
        }

        var filteredPosts = new List<PostDto>();
            foreach (var post in posts)
            {
                string? pUriKey = post.Uri?.ToLower();
                string? rkey = pUriKey?.Split('/').LastOrDefault()?.ToLower();

                // Sync metadata helper (Recursive for parent/quote)
                void SyncMetadata(PostDto target)
                {
                    if (target == null) return;

                    if (resolvedPosts.TryGetValue(target.Uri ?? "", out var rp))
                    {
                        target.Content = rp.Content;
                        target.Author = rp.Author;
                        target.Media = rp.Media;
                        target.ImageUrls = rp.ImageUrls;
                        target.VideoUrl = rp.VideoUrl;
                        target.LinkPreview = rp.LinkPreview;
                        target.LikesCount = rp.LikesCount;
                        target.RepostsCount = rp.RepostsCount;
                        target.RepliesCount = rp.RepliesCount;
                        target.Labels = rp.Labels;
                        target.QuotePost = rp.QuotePost;
                    }
                    else if (bypassRemoteCache && remoteInteractionCache.TryGetValue(target.Uri ?? "", out var ri))
                    {
                        // [FIX] Even if the post exists in DB, if we are bypassing cache, update counts.
                        target.LikesCount = ri.TryGetProperty("likeCount", out var lhc) ? lhc.GetInt32() : target.LikesCount;
                        target.RepostsCount = ri.TryGetProperty("repostCount", out var rhc) ? rhc.GetInt32() : target.RepostsCount;
                        target.RepliesCount = ri.TryGetProperty("replyCount", out var rlhc) ? rlhc.GetInt32() : target.RepliesCount;
                    }

                    if (target.Author != null && resolvedAuthors.TryGetValue(target.Author.Did ?? "", out var ra))
                    {
                        target.Author.Id = ra.Id;
                        target.Author.Handle = ra.Handle;
                        target.Author.DisplayName = ra.DisplayName;
                        target.Author.AvatarUrl = ra.AvatarUrl;
                    }

                    if (target.ParentPost != null) SyncMetadata(target.ParentPost);
                    if (target.QuotePost != null) SyncMetadata(target.QuotePost);
                }

                SyncMetadata(post);
                if (post.QuotePost?.Author != null && resolvedAuthors.TryGetValue(post.QuotePost.Author.Did ?? "", out var rqa))
                {
                    post.QuotePost.Author.Id = rqa.Id;
                    post.QuotePost.Author.Handle = rqa.Handle;
                    post.QuotePost.Author.DisplayName = rqa.DisplayName;
                    post.QuotePost.Author.AvatarUrl = rqa.AvatarUrl;
                }

                // --- CONTENT FILTERING LOGIC ---
                var postLabels = activeLabels.GetValueOrDefault(post.Uri ?? "", new List<string>()).Concat(post.Labels).Distinct().ToList();
                var authorLabels = activeLabels.GetValueOrDefault(post.Author?.Did ?? "", new List<string>()).Concat(post.Author?.Labels ?? new List<string>()).Distinct().ToList();
                var quoteLabels = post.QuotePost != null ? activeLabels.GetValueOrDefault(post.QuotePost.Uri ?? "", new List<string>()).Concat(post.QuotePost.Labels).Distinct().ToList() : new List<string>();
                var quoteAuthorLabels = post.QuotePost?.Author?.Did != null ? activeLabels.GetValueOrDefault(post.QuotePost.Author.Did, new List<string>()).Concat(post.QuotePost.Author?.Labels ?? new List<string>()).Distinct().ToList() : new List<string>();
                var combinedLabels = postLabels.Concat(authorLabels).Concat(quoteLabels).Concat(quoteAuthorLabels).Distinct().ToList();

                if (combinedLabels.Any())
                {
                    bool shouldHide = false;
                    string? warnReason = null;

                    foreach (var label in combinedLabels)
                    {
                        string filter = "show"; // default
                        string category = "";

                        var isAdult = label == "porn" || label == "sexual" || label == "nudity" || label == "graphic-media" || label == "nsfw" || label == "adult" || label == "sexual-explicit" || label == "sexual-suggestive";

                        if (label == "porn" || label == "nsfw" || label == "adult" || label == "sexual-explicit") { 
                            filter = userSettings?.AdultContentFilter ?? (userSettings?.EnableAdultContent == true ? "hide" : "hide"); 
                            category = "adult_content";
                        }
                        else if (label == "sexual" || label == "sexual-suggestive") { 
                            filter = userSettings?.SexuallyExplicitFilter ?? (userSettings?.EnableAdultContent == true ? "warn" : "hide"); 
                            category = "sexually_explicit";
                        }
                        else if (label == "graphic-media" || label == "gore" || label == "violence") { 
                            filter = userSettings?.GraphicMediaFilter ?? (userSettings?.EnableAdultContent == true ? "warn" : "hide"); 
                            category = "graphic_media";
                        }
                        else if (label == "nudity") { 
                            filter = userSettings?.NonSexualNudityFilter ?? (userSettings?.EnableAdultContent == true ? "show" : "hide"); 
                            category = "non_sexual_nudity";
                        }
                        else if (label == "!hide") {
                            filter = "hide";
                            category = "Sensitive Content";
                        }
                        else if (label == "!warn") {
                            filter = "warn";
                            category = "Sensitive Content";
                        }
                        else if (label == "!no-unauthenticated" && (viewerId == null || viewerId == Guid.Empty)) {
                            filter = "hide";
                            category = "Authentication Required";
                        }
                        
                        // Override if Adult Content is disabled globally
                        if (userSettings?.EnableAdultContent == false && isAdult)
                        {
                            filter = "hide";
                        }

                        if (filter == "hide") 
                        { 
                            if (forceDropHidden) { shouldHide = true; break; }
                            else { 
                                warnReason = category; 
                                post.MuteInfo.Behavior = "hide"; 
                                shouldHide = false;
                                break; // 'hide' priority
                            }
                        }
                        if (filter == "warn" && post.MuteInfo.Behavior != "hide") 
                        { 
                            warnReason = category; 
                            post.MuteInfo.Behavior = "warn";
                        }
                    }

                    if (shouldHide) continue;
                    if (warnReason != null) {
                        post.MuteInfo.IsMuted = true;
                        // Behavior is already set inside the loop for hide/warn priority
                        if (string.IsNullOrEmpty(post.MuteInfo.Behavior) || post.MuteInfo.Behavior == "none")
                            post.MuteInfo.Behavior = "warn"; 
                        post.MuteInfo.Reason = warnReason;
                    }
                }
                // --- END CONTENT FILTERING LOGIC ---
                
                // Muted Words & Tags Filtering
                post.MuteInfo ??= new PostMuteDto(); // ensure never null
                if (mutedWords.Any())
                {
                    bool isMutedByWord = false;
                    foreach (var mw in mutedWords)
                    {
                        // [NEW] Skip expired muted words
                        if (mw.ExpiresAt.HasValue && mw.ExpiresAt.Value < DateTime.UtcNow)
                            continue;

                        // [NEW] Respect ExcludeFollowing
                        if (mw.ExcludeFollowing && post.Author != null && !string.IsNullOrEmpty(post.Author.Did) && followedDids.Contains(post.Author.Did))
                            continue;

                        var targetsRaw = mw.Targets;
                        var targets = (string.IsNullOrWhiteSpace(targetsRaw) ? "content" : targetsRaw).Split(',').Select(t => t.Trim().ToLower()).Where(t => !string.IsNullOrEmpty(t)).ToList();
                        if (!targets.Any()) targets.Add("content");
                        
                        // Check Content
                        if (targets.Contains("content") && !string.IsNullOrEmpty(post.Content))
                        {
                            if (post.Content.ToLower().Contains(mw.Word.ToLower()))
                            {
                                isMutedByWord = true;
                            }
                        }

                        // Check Tags
                        if (!isMutedByWord && targets.Contains("tag") && post.Tags != null && post.Tags.Any())
                        {
                            if (post.Tags.Any(t => t.ToLower() == mw.Word.ToLower().Replace("#", "")))
                            {
                                isMutedByWord = true;
                            }
                        }

                        if (isMutedByWord)
                        {
                            post.MuteInfo ??= new PostMuteDto();
                            post.MuteInfo.IsMuted = true;
                            post.MuteInfo.Behavior = mw.MuteBehavior == "hide" ? "hide" : "warn";
                            post.MuteInfo.Reason = "muted_word";
                            _logger.LogInformation("[PostService] MutedWord hit: word='{Word}' behavior='{Behavior}' postUri='{Uri}' content='{ContentSnippet}'",
                                mw.Word, mw.MuteBehavior, post.Uri, post.Content?.Substring(0, Math.Min(50, post.Content?.Length ?? 0)));
                            break;
                        }
                    }

                    if (isMutedByWord && post.MuteInfo.Behavior == "hide" && forceDropHidden)
                    {
                        continue;
                    }
                }

                // Apply Timeline Filtering
                if (isTimeline)
                {
                    var sReplies = userSettings?.ShowReplies ?? true;
                    var sQuotes = userSettings?.ShowQuotePosts ?? true;
                    var sReposts = userSettings?.ShowReposts ?? true;

                    // Filter Replies
                    if (sReplies == false && post.ReplyToPostId != null)
                    {
                        continue;
                    }

                    // Filter Quote Posts
                    if (sQuotes == false && post.QuotePostId != null)
                    {
                        continue;
                    }

                    // Filter Reposts
                    if (sReposts == false && post.RepostedBy != null)
                    {
                        post.RepostedBy = null;
                    }

                    // Filter Reposts from accounts with "Hide Reposts" enabled
                    if (post.RepostedBy != null && hiddenRepostUserIds.Contains(post.RepostedBy.Id))
                    {
                        continue;
                    }
                }
                // Filter out deleted, muted or blocked users
                if (post.IsDeleted || post.Author == null ||
                    mutedUserIds.Contains(post.Author.Id) || 
                    blockedUserIds.Contains(post.Author.Id) || 
                    blockedByUserIds.Contains(post.Author.Id) ||
                    listMutedUserIds.Contains(post.Author.Id))
                {
                    _logger.LogWarning("[PostService] EnrichAndFilterPostsAsync: Filtering out Post {PostId} - Deleted: {IsDeleted}, AuthorNull: {AuthorNull}, Muted: {Muted}, Blocked: {Blocked}", 
                        post.Id, post.IsDeleted, post.Author == null, 
                        post.Author != null && mutedUserIds.Contains(post.Author.Id), 
                        post.Author != null && (blockedUserIds.Contains(post.Author.Id) || blockedByUserIds.Contains(post.Author.Id)));
                    continue;
                }


                if (post.Author != null)
                {
                    post.Author.Viewer = new AuthorViewerDto
                    {
                        Muted = mutedUserIds.Contains(post.Author.Id),
                        BlockedBy = blockedByUserIds.Contains(post.Author.Id),
                        Blocking = blockingUris.TryGetValue(post.Author.Id, out var bUri) ? bUri : null,
                        Following = (post.Author.Did != null && followedDidToUri.TryGetValue(post.Author.Did, out var fdUri)) ? fdUri : 
                                    (followingUris.TryGetValue(post.Author.Id, out var fUri) ? fUri : null)
                    };
                    post.Author.IsFollowing = post.Author.Viewer.Following != null;
                    post.Author.FollowingReference = post.Author.Viewer.Following;
                }

                string? remoteAppViewLike = null;
                string? remoteAppViewRepost = null;
                
                // [NEW] Robust AppView lookup: try raw URI, then canonical DID-based URI
                string? canonicalUri = (post.Author != null && !string.IsNullOrEmpty(post.Author.Did) && !string.IsNullOrEmpty(post.Tid))
                    ? $"at://{post.Author.Did}/app.bsky.feed.post/{post.Tid}".ToLower()
                    : null;

                bool TryGetRemoteInteraction(string key, out JsonElement val) => remoteInteractionCache.TryGetValue(key.ToLower(), out val);

                if (((pUriKey != null && TryGetRemoteInteraction(pUriKey, out var rm1)) || (canonicalUri != null && TryGetRemoteInteraction(canonicalUri, out rm1))) 
                    && rm1.TryGetProperty("viewer", out var pvMain))
                {
                    if (pvMain.TryGetProperty("like", out var pvlMain) && pvlMain.ValueKind != JsonValueKind.Null) remoteAppViewLike = pvlMain.GetString();
                    if (pvMain.TryGetProperty("repost", out var pvrMain) && pvrMain.ValueKind != JsonValueKind.Null) remoteAppViewRepost = pvrMain.GetString();
                }

                rkey = !string.IsNullOrEmpty(post.Tid) ? post.Tid.ToLower() : pUriKey?.Split('/').LastOrDefault()?.ToLower();
                post.Viewer = new PostViewerDto
                {
                    Like = remoteAppViewLike ??
                           ((pUriKey != null && likedPostUrisByUri.TryGetValue(pUriKey, out var lu)) ? lu : 
                           (canonicalUri != null && likedPostUrisByUri.TryGetValue(canonicalUri, out var lcu)) ? lcu :
                           (rkey != null && rkeyToLikedUri.TryGetValue(rkey, out var rlu)) ? rlu :
                           likedPostUrisById.TryGetValue(post.Id, out var li) ? li : post.Viewer?.Like),
                    Repost = remoteAppViewRepost ?? 
                             ((pUriKey != null && repostPostUrisByUri.TryGetValue(pUriKey, out var ru)) ? ru : 
                             (canonicalUri != null && repostPostUrisByUri.TryGetValue(canonicalUri, out var rcu)) ? rcu :
                             (rkey != null && rkeyToRepostUri.TryGetValue(rkey, out var rru)) ? rru :
                             repostPostUrisById.TryGetValue(post.Id, out var ri) ? ri : post.Viewer?.Repost)
                };
                // Robust Bookmark Matching: check by rkey (did-based), ID, or absolute URI (DID or Handle based)
                bool isBookmarked = (rkey != null && bookmarkedRkeys.Contains(rkey)) ||
                                    bookmarkedIds.Contains(post.Id) ||
                                    (pUriKey != null && bookmarkedUris.Contains(pUriKey)) ||
                                    (canonicalUri != null && bookmarkedUris.Contains(canonicalUri));

                // Fallback for URIs that might use handle instead of DID or vice versa in bookmarkedUris set
                if (!isBookmarked && !string.IsNullOrEmpty(post.Uri) && post.Author != null)
                {
                    var uriParts = post.Uri.Split('/');
                    if (uriParts.Length >= 4) {
                       var altUri1 = $"at://{post.Author.Did}/app.bsky.feed.post/{uriParts.Last()}".ToLower();
                       var altUri2 = $"at://{post.Author.Handle}/app.bsky.feed.post/{uriParts.Last()}".ToLower();
                       isBookmarked = bookmarkedUris.Contains(altUri1) || bookmarkedUris.Contains(altUri2);
                    }
                }

                // Final safety: check if any of the Author's known handles/DIDs match a bookmark with this Rkey
                if (!isBookmarked && rkey != null && post.Author != null)
                {
                    if (!string.IsNullOrEmpty(post.Author.Did) && bookmarkedUris.Contains($"at://{post.Author.Did.ToLower()}/app.bsky.feed.post/{rkey}")) isBookmarked = true;
                    if (!isBookmarked && !string.IsNullOrEmpty(post.Author.Handle) && bookmarkedUris.Contains($"at://{post.Author.Handle.ToLower()}/app.bsky.feed.post/{rkey}")) isBookmarked = true;
                }

                post.IsBookmarked = isBookmarked;
                // Final Sync of boolean flags from Viewer state
                post.IsLiked = post.Viewer?.Like != null || (pUriKey != null && likedPostUrisByUri.ContainsKey(pUriKey)) || likedPostUrisById.ContainsKey(post.Id);
                post.IsReposted = post.Viewer?.Repost != null || (pUriKey != null && repostPostUrisByUri.ContainsKey(pUriKey)) || repostPostUrisById.ContainsKey(post.Id);
                post.IsBookmarked = isBookmarked;

                // Consolidation: If local interaction exists but was missed by AppView (or AppView failed),
                // ensure the high-level flags and Viewer objects are populated.
                if (post.IsLiked && post.Viewer.Like == null)
                {
                    post.Viewer.Like = (pUriKey != null && likedPostUrisByUri.TryGetValue(pUriKey, out var lu2)) ? lu2 : 
                                       (rkey != null && rkeyToLikedUri.TryGetValue(rkey, out var rlu2)) ? rlu2 : 
                                       likedPostUrisById.TryGetValue(post.Id, out var li2) ? li2 : "local";
                }
                if (post.IsReposted && post.Viewer.Repost == null)
                {
                    post.Viewer.Repost = (pUriKey != null && repostPostUrisByUri.TryGetValue(pUriKey, out var ru2)) ? ru2 : 
                                         (rkey != null && rkeyToRepostUri.TryGetValue(rkey, out var rru2)) ? rru2 : 
                                         repostPostUrisById.TryGetValue(post.Id, out var ri2) ? ri2 : "local";
                }

                if (post.IsBookmarked || post.IsLiked || post.IsReposted)
                {
                    _logger.LogInformation("[EnrichAndFilterPostsAsync] FINAL STATUS: Post={PostId}, Bookmarked={B}, Liked={L}, Reposted={R}, ViewerLike={VLike}", 
                        post.Id, post.IsBookmarked, post.IsLiked, post.IsReposted, post.Viewer?.Like ?? "null");
                }

                // Look up local interaction counts
                localLikesCounts.TryGetValue(post.Id, out var localLikes);
                localRepostsCounts.TryGetValue(post.Id, out var localReposts);
                
                // UNIFIED BOOKMARK COUNT: Use local ID match OR canonical URI match for accuracy
                localBookmarksCounts.TryGetValue(post.Id, out var localBookmarks);
                if (localBookmarks == 0 && pUriKey != null)
                {
                    localBookmarksCountsByUri.TryGetValue(pUriKey, out localBookmarks);
                }
                if (localBookmarks == 0 && post.Author != null && !string.IsNullOrEmpty(post.Tid)) {
                    var canonical = $"at://{post.Author.Did}/app.bsky.feed.post/{post.Tid}".ToLower();
                    localBookmarksCountsByUri.TryGetValue(canonical, out localBookmarks);
                }

                localRepliesCounts.TryGetValue(post.Id, out var localReplies);
                localQuotesCounts.TryGetValue(post.Id, out var localQuotes);


                // Sync with AT-Proto status and counts if available from cache (Case-Insensitive)
                // Get remote post data using robust rkey-backed lookup
                JsonElement remotePost = default;
                bool hasRemotePost = (pUriKey != null && remoteInteractionCache.TryGetValue(pUriKey, out remotePost)) ||
                                     (rkey != null && remotePostsByRkey.TryGetValue(rkey, out remotePost));

                if (bypassRemoteCache)
                {
                    _logger.LogInformation("[EnrichAndFilterPostsAsync] RECONCILE: Post={PostId}, pUriKey={pUriKey}, rkey={rkey}, hasInCache={InCache}, hasInRkeyCache={InRkeyCache}",
                        post.Id, pUriKey ?? "null", rkey ?? "null", pUriKey != null && remoteInteractionCache.ContainsKey(pUriKey), rkey != null && remotePostsByRkey.ContainsKey(rkey));
                }

                if (hasRemotePost)
                {
                    if (remotePost.TryGetProperty("viewer", out var v))
                    {
                          if (v.TryGetProperty("like", out var vl))
                          {
                              // AUTHENTIC TRUTH from AppView
                              post.Viewer.Like = vl.ValueKind != JsonValueKind.Null ? vl.GetString() : null; 
                              post.IsLiked = post.Viewer.Like != null;
                          }
                          
                          if (v.TryGetProperty("repost", out var vr))
                          {
                              // AUTHENTIC TRUTH from AppView
                              post.Viewer.Repost = vr.ValueKind != JsonValueKind.Null ? vr.GetString() : null;
                              post.IsReposted = post.Viewer.Repost != null;
                          }
                    }
                    else if (!string.IsNullOrEmpty(token))
                    {
                         // AppView returned the post but NO viewer object, and we HAVE a token.
                         // This means the viewer has NO interaction with this post on Bluesky.
                         post.Viewer.Like = null;
                         post.Viewer.Repost = null;
                         post.IsLiked = false;
                         post.IsReposted = false;
                    }
                    
                    // Always refresh content and media/embed from AppView for remote posts — local DB may have
                    // stub or incomplete records, so AppView is the authoritative source for display.
                    bool isStubContentRoot = string.IsNullOrEmpty(post.Content) || post.Content.Contains("[Remote interaction");
                    bool hasNoMediaRoot = post.Media == null || post.Media.Count == 0;
                    
                    if (isStubContentRoot || hasNoMediaRoot)
                    {
                        var mappedRoot = MapBlueskyPost(remotePost);
                        if (mappedRoot != null)
                        {
                            // Take content if it's not a placeholder (even if it's empty, e.g. media-only post)
                            if (isStubContentRoot && (mappedRoot.Content == null || !mappedRoot.Content.Contains("[Remote interaction")))
                            {
                                _logger.LogInformation("[HYDRATION-DEBUG] Hydrating Content for {Uri}: '{Old}' -> '{New}'", post.Uri, post.Content, mappedRoot.Content ?? "");
                                post.Content = mappedRoot.Content ?? "";
                                post.Facets = mappedRoot.Facets;
                            }
                            else
                            {
                                _logger.LogInformation("[HYDRATION-DEBUG] Skipping Content for {Uri}: isStub={IsStub}, mappedHasStub={MappedStub}", post.Uri, isStubContentRoot, mappedRoot.Content?.Contains("[Remote interaction") ?? false);
                            }

                            if (hasNoMediaRoot && mappedRoot.Media != null && mappedRoot.Media.Count > 0)
                            {
                                _logger.LogInformation("[HYDRATION-DEBUG] Hydrating Media for {Uri}: Count={Count}", post.Uri, mappedRoot.Media.Count);
                                post.Media = mappedRoot.Media;
                                post.ImageUrls = mappedRoot.ImageUrls;
                                post.VideoUrl = mappedRoot.VideoUrl;
                                post.LinkPreview = mappedRoot.LinkPreview;
                            }
                            
                            post.Tags = mappedRoot.Tags;
                            post.Language = mappedRoot.Language;
                            
                            if (post.Author != null && mappedRoot.Author != null)
                            {
                                bool isAuthorPlaceholder = string.IsNullOrEmpty(post.Author.DisplayName) || post.Author.Handle == post.Author.Did || post.Author.Handle == "unknown";
                                if (isAuthorPlaceholder)
                                {
                                    _logger.LogInformation("[HYDRATION-DEBUG] Hydrating Author for {Uri}: handle='{Handle}'", post.Uri, mappedRoot.Author.Handle);
                                    post.Author.DisplayName = mappedRoot.Author.DisplayName ?? post.Author.DisplayName;
                                    post.Author.AvatarUrl = mappedRoot.Author.AvatarUrl ?? post.Author.AvatarUrl;
                                    post.Author.Handle = mappedRoot.Author.Handle ?? post.Author.Handle;
                                    post.Author.Username = mappedRoot.Author.Username ?? post.Author.Username;
                                }
                            }
                        }
                        else
                        {
                            _logger.LogWarning("[HYDRATION-DEBUG] MapBlueskyPost returned NULL for {Uri}", post.Uri);
                        }
                    }
                    else if (remotePost.TryGetProperty("embed", out var embed))
                    {
                        MapEmbedToDto(post, embed);
                    }

                    // THIN-CLIENT: strictly prioritize AppView counts for remote posts
                    bool isRemote = !string.IsNullOrEmpty(post.Uri) && !post.Uri.Contains(_localDomain); 
                    if (isRemote)
                    {
                        // Sync Author metadata and Post identifiers from AppView
                        if (remotePost.TryGetProperty("uri", out var uriProp)) post.Uri = uriProp.GetString();
                        if (remotePost.TryGetProperty("cid", out var cidProp)) post.Cid = cidProp.GetString();

                        if (remotePost.TryGetProperty("author", out var remAuth) && post.Author != null)
                        {
                            if (string.IsNullOrEmpty(post.Author.DisplayName) && remAuth.TryGetProperty("displayName", out var dn)) post.Author.DisplayName = dn.GetString();
                            if (string.IsNullOrEmpty(post.Author.AvatarUrl) && remAuth.TryGetProperty("avatar", out var av)) post.Author.AvatarUrl = av.GetString();
                        }

                        if (remotePost.TryGetProperty("likeCount", out var lc)) post.LikesCount = lc.GetInt32();
                        if (remotePost.TryGetProperty("repostCount", out var rc)) post.RepostsCount = rc.GetInt32();
                        if (remotePost.TryGetProperty("replyCount", out var rpc)) post.RepliesCount = rpc.GetInt32();
                        if (remotePost.TryGetProperty("quoteCount", out var qc)) post.QuotesCount = qc.GetInt32();
                        
                        post.BookmarksCount = localBookmarks;
                    }
                    else
                    {
                        // Use local counts for local posts (with remote cache fallback if applicable)
                        post.LikesCount = localLikes;
                        post.RepostsCount = localReposts;
                        post.RepliesCount = localReplies;
                        post.QuotesCount = localQuotes;
                        post.BookmarksCount = localBookmarks;
                    }
                }
                else 
                {
                    // Fallback to purely local data
                    post.LikesCount = localLikes;
                    post.RepostsCount = localReposts;
                    post.RepliesCount = localReplies;
                    post.QuotesCount = localQuotes;
                    post.BookmarksCount = localBookmarks;
                }

                // Final Sync of boolean flags from Viewer state
                post.IsLiked = post.Viewer?.Like != null || (pUriKey != null && likedPostUrisByUri.ContainsKey(pUriKey)) || likedPostUrisById.ContainsKey(post.Id);
                post.IsReposted = post.Viewer?.Repost != null || (pUriKey != null && repostPostUrisByUri.ContainsKey(pUriKey)) || repostPostUrisById.ContainsKey(post.Id);

                if (hasRemotePost)
                {
                    TryApplyOpThreadMetadata(post, remotePost);
                    var remoteRec = remotePost.TryGetProperty("record", out var rrProp) ? rrProp : default;
                    var remoteEditedAt = TryExtractEditedAt(remotePost, remoteRec);
                    if (remoteEditedAt.HasValue)
                    {
                        post.EditedAt = remoteEditedAt.Value;
                        var mappedEdited = MapBlueskyPost(remotePost);
                        if (mappedEdited != null)
                        {
                            post.Content = mappedEdited.Content ?? post.Content;
                            post.Facets = mappedEdited.Facets;
                        }
                    }
                }

                // Strictly author-only private post view count hydration (stripped for all non-authors)
                bool isViewerAuthor = viewerId != Guid.Empty && post.Author != null &&
                    (post.Author.Id == viewerId ||
                     (!string.IsNullOrEmpty(viewerUser?.Did) && string.Equals(post.Author.Did, viewerUser.Did, StringComparison.OrdinalIgnoreCase)));
                if (isViewerAuthor && (userSettings?.EnablePostViewCounts ?? true))
                {
                    localViewCounts.TryGetValue(post.Id, out var localViews);
                    int remoteViews = 0;
                    if (hasRemotePost && remotePost.TryGetProperty("viewCount", out var vcProp) && vcProp.ValueKind == JsonValueKind.Number && vcProp.TryGetInt32(out var vcInt))
                    {
                        remoteViews = vcInt;
                    }
                    int shadowViews = 0;
                    if (localViews == 0 && posts.Count <= 3 && !string.IsNullOrEmpty(pUriKey))
                    {
                        shadowViews = await GetShadowViewCountAsync(pUriKey);
                    }
                    post.ViewCount = Math.Max(remoteViews, localViews > 0 ? localViews : shadowViews);
                }
                else
                {
                    post.ViewCount = null;
                }


                if (post.ParentPost != null)
                {
                    string? parentUriKey = post.ParentPost.Uri?.ToLower();
                    bool isRemoteParent = !string.IsNullOrEmpty(post.ParentPost.Uri) && !post.ParentPost.Uri.Contains(_localDomain);
                    if (isRemoteParent && parentUriKey != null && remoteInteractionCache.TryGetValue(parentUriKey, out var remoteParent))
                    {
                        if (remoteParent.TryGetProperty("likeCount", out var lc)) post.ParentPost.LikesCount = lc.GetInt32();
                        if (remoteParent.TryGetProperty("repostCount", out var rc)) post.ParentPost.RepostsCount = rc.GetInt32();
                        if (remoteParent.TryGetProperty("replyCount", out var rpc)) post.ParentPost.RepliesCount = rpc.GetInt32();
                        if (remoteParent.TryGetProperty("quoteCount", out var qc)) post.ParentPost.QuotesCount = qc.GetInt32();
                        
                        if (remoteParent.TryGetProperty("record", out var rec))
                        {
                            if (rec.TryGetProperty("text", out var txt)) post.ParentPost.Content = txt.GetString();
                            if (rec.TryGetProperty("createdAt", out var cat)) 
                            { 
                                if (DateTime.TryParse(cat.GetString(), out var dt)) post.ParentPost.CreatedAt = dt; 
                            }
                        }

                        if (remoteParent.TryGetProperty("embed", out var embed)) MapEmbedToDto(post.ParentPost, embed);

                        // [Fix] Hydrate ParentPost interaction state
                        if (remoteParent.TryGetProperty("viewer", out var pv))
                        {
                            post.ParentPost.Viewer ??= new PostViewerDto();
                            if (pv.TryGetProperty("like", out var pvl)) post.ParentPost.Viewer.Like = pvl.GetString();
                            if (pv.TryGetProperty("repost", out var pvr)) post.ParentPost.Viewer.Repost = pvr.GetString();
                        }


                        // Also hydrate parent's author if missing metadata can be inferred (rudimentary fallback if ResolveRemoteProfile isn't fast enough)
                        if (remoteParent.TryGetProperty("author", out var remAuth) && post.ParentPost.Author != null)
                        {
                            if (remAuth.TryGetProperty("displayName", out var dn)) post.ParentPost.Author.DisplayName = dn.GetString();
                            if (remAuth.TryGetProperty("avatar", out var av)) post.ParentPost.Author.AvatarUrl = av.GetString();
                            if (remAuth.TryGetProperty("handle", out var hndl)) 
                            {
                                post.ParentPost.Author.Handle = hndl.GetString();
                                post.ReplyToHandle = post.ParentPost.Author.Handle; // Sync to child
                            }
                        }
                    }

                    // [Fix] Sync boolean interaction flags for ParentPost
                    if (parentUriKey != null)
                    {
                        var prkey = parentUriKey.Split('/').LastOrDefault();
                        post.ParentPost.IsBookmarked = (prkey != null && bookmarkedRkeys.Contains(prkey)) || bookmarkedIds.Contains(post.ParentPost.Id);
                        post.ParentPost.IsLiked = post.ParentPost.Viewer?.Like != null || likedPostUrisByUri.ContainsKey(parentUriKey);
                        post.ParentPost.IsReposted = post.ParentPost.Viewer?.Repost != null || repostPostUrisByUri.ContainsKey(parentUriKey);
                    }
                }

                if (post.QuotePost != null)
                {
                    string? quoteUriKey = post.QuotePost.Uri?.ToLower();
                    bool isRemoteQuote = !string.IsNullOrEmpty(post.QuotePost.Uri) && !post.QuotePost.Uri.Contains(_localDomain);
                    if (isRemoteQuote && quoteUriKey != null && remoteInteractionCache.TryGetValue(quoteUriKey, out var remoteQuote))
                    {
                        if (remoteQuote.TryGetProperty("likeCount", out var lc)) post.QuotePost.LikesCount = lc.GetInt32();
                        if (remoteQuote.TryGetProperty("repostCount", out var rc)) post.QuotePost.RepostsCount = rc.GetInt32();
                        if (remoteQuote.TryGetProperty("replyCount", out var rpc)) post.QuotePost.RepliesCount = rpc.GetInt32();
                        if (remoteQuote.TryGetProperty("quoteCount", out var qc)) post.QuotePost.QuotesCount = qc.GetInt32();

                        if (remoteQuote.TryGetProperty("embed", out var embed)) MapEmbedToDto(post.QuotePost, embed);

                        // [Fix] Hydrate QuotePost interaction state
                        if (remoteQuote.TryGetProperty("viewer", out var qv))
                        {
                            post.QuotePost.Viewer ??= new PostViewerDto();
                            if (qv.TryGetProperty("like", out var qvl)) post.QuotePost.Viewer.Like = qvl.GetString();
                            if (qv.TryGetProperty("repost", out var qvr)) post.QuotePost.Viewer.Repost = qvr.GetString();
                        }
                    }

                    // [Fix] Sync boolean interaction flags for QuotePost
                    if (quoteUriKey != null)
                    {
                        var qrkey = quoteUriKey.Split('/').LastOrDefault();
                        post.QuotePost.IsBookmarked = (qrkey != null && bookmarkedRkeys.Contains(qrkey)) || bookmarkedIds.Contains(post.QuotePost.Id);
                        post.QuotePost.IsLiked = post.QuotePost.Viewer?.Like != null || likedPostUrisByUri.ContainsKey(quoteUriKey);
                        post.QuotePost.IsReposted = post.QuotePost.Viewer?.Repost != null || repostPostUrisByUri.ContainsKey(quoteUriKey);
                    }
                }

                // High-level boolean flags ensure interaction status is available to all clients.
                // NOTE: DO NOT blindly overwrite IsLiked with Viewer?.Like != null here,
                // because local database matches (OR logic) might have validated it.
                // Instead, if the flags were validated locally but Viewer fields are missing, backfill them:
                if (post.IsLiked && post.Viewer?.Like == null) 
                { 
                    post.Viewer ??= new PostViewerDto(); 
                    post.Viewer.Like = "local"; 
                }
                if (post.IsReposted && post.Viewer?.Repost == null) 
                { 
                    post.Viewer ??= new PostViewerDto(); 
                    post.Viewer.Repost = "local"; 
                }

                // Finally ensure Bookmarked flag honors local db matches securely
                post.IsBookmarked = post.IsBookmarked || 
                                    (rkey != null && bookmarkedRkeys.Contains(rkey)) ||
                                    (post.Id != Guid.Empty && bookmarkedIds.Contains(post.Id));


                // [REFACTORED] Pinned logic removed from generic enrichment as it's profile-context specific.
                // It is now handled directly in GetUserPostsAsync for the profile owner.

                // Calculate CanReply logic
                if (post.Author.Id == viewerId)
                {
                    post.CanReply = true;
                }
                else
                {
                    var restriction = post.ReplyRestriction?.ToLower()?.Trim() ?? "anyone";
                    if (restriction == "anyone")
                    {
                        post.CanReply = true;
                    }
                    else if (restriction == "none" || restriction == "no_one")
                    {
                        post.CanReply = false;
                    }
                    else if (restriction == "followed")
                    {
                        // Author follows viewer OR viewer is mentioned
                        bool follows = usersFollowingViewerIds.Contains(post.Author.Id);
                        if (follows)
                        {
                            post.CanReply = true;
                        }
                        else
                        {
                            post.CanReply = await IsUserMentionedAsync(post.Content, viewerHandle);
                        }
                    }
                    else if (restriction == "mentioned")
                    {
                        post.CanReply = await IsUserMentionedAsync(post.Content, viewerHandle);
                    }
                    else
                    {
                        post.CanReply = false; 
                    }
                }

                if (post.Viewer != null)
                {
                    post.Viewer.ReplyDisabled = !post.CanReply;
                    post.Viewer.EmbeddingDisabled = (post.AllowQuotes == false);
                }

                if (mutedWords.Any())
                {
                    var content = post.Content?.ToLower() ?? "";
                    var tags = (post.Tags ?? new List<string>())
                        .Concat(post.Interests ?? new List<string>())
                        .Where(t => t != null)
                        .Select(t => NormalizeMutedWordTerm(t))
                        .Where(t => !string.IsNullOrWhiteSpace(t))
                        .ToHashSet();

                    var matchingWord = mutedWords.FirstOrDefault(mw =>
                        MutedWordAppliesToPost(mw, post, content, tags, followedDids));

                    if (matchingWord != null)
                    {
                        if (matchingWord.MuteBehavior == "hide") continue;
                        
                        post.MuteInfo = new PostMuteDto
                        {
                            IsMuted = true,
                            Behavior = "warn",
                            Reason = matchingWord.Word
                        };
                    }
                }
                filteredPosts.Add(post);
            }

            _logger.LogInformation("[PostService] EnrichAndFilterPostsAsync: Output Count={OutputCount}", filteredPosts.Count());
            return filteredPosts;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[PostService] EnrichAndFilterPostsAsync Error: {Message}", ex.Message);
            return posts; // Return unenriched posts as fallback to prevent 500
        }
    }

    private static bool MutedWordAppliesToPost(
        MutedWord mutedWord,
        PostDto post,
        string normalizedContent,
        HashSet<string> normalizedTags,
        HashSet<string> followedDids)
    {
        if (string.IsNullOrWhiteSpace(mutedWord.Word))
        {
            return false;
        }

        if (mutedWord.ExpiresAt.HasValue && mutedWord.ExpiresAt.Value <= DateTime.UtcNow)
        {
            return false;
        }

        var authorDid = post.Author?.Did;
        if (mutedWord.ExcludeFollowing && !string.IsNullOrWhiteSpace(authorDid) && followedDids.Contains(authorDid))
        {
            return false;
        }

        var normalizedWord = NormalizeMutedWordTerm(mutedWord.Word);
        if (string.IsNullOrWhiteSpace(normalizedWord))
        {
            return false;
        }

        var targets = ParseMutedWordTargets(mutedWord.Targets);
        var contentMatches = targets.Contains("content") && normalizedContent.Contains(normalizedWord, StringComparison.Ordinal);
        var tagMatches = targets.Contains("tag") && normalizedTags.Contains(normalizedWord);
        return contentMatches || tagMatches;
    }

    private static HashSet<string> ParseMutedWordTargets(string? targets)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in (targets ?? "content").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(target, "content", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(target, "tag", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(target.ToLowerInvariant());
            }
        }

        if (result.Count == 0)
        {
            result.Add("content");
        }

        return result;
    }

    private static string NormalizeMutedWordTerm(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return value.Trim().TrimStart('#').ToLowerInvariant();
    }

    public async Task<PostDto> CreatePostAsync(Guid userId, CreatePostRequest request)
    {
        Notification? quoteNotification = null;
        var lockKey = $"lock:create_post:{userId}";
        if (!await _cacheService.TryLockAsync(lockKey, TimeSpan.FromSeconds(3)))
        {
            throw new Exception("Please wait a moment before posting again.");
        }

        UserSetting? userSettings = null;
        try
        {
            userSettings = await _unitOfWork.UserSettings.GetByIdAsync(userId);
        }
        catch (Exception ex)
        {
            System.Console.WriteLine($"[PostService] CreatePostAsync: Error fetching UserSettings for {userId}: {ex.Message}. Using defaults.");
        }

        var replyRestriction = request.ReplyRestriction ?? userSettings?.DefaultReplyRestriction ?? "anyone";
        var allowQuotes = request.AllowQuotes ?? userSettings?.DefaultAllowQuotes ?? true;
        var language = request.Language;

        if (!string.IsNullOrEmpty(request.Content) && request.Content.Length > 300)
        {
            throw new Exception("Post content exceeds 300 characters.");
        }

        try
        {
            var author = await _unitOfWork.Users.GetByIdAsync(userId);
            var tid = GenerateTid();
            var uriStr = author != null ? $"at://{author.Did}/app.bsky.feed.post/{tid}" : null;

            Guid? replyToPostId = Guid.TryParse(request.ReplyToPostId, out var rpid) ? rpid : null;
            if (replyToPostId == Guid.Empty) replyToPostId = null;
            if (replyToPostId == null && !string.IsNullOrEmpty(request.ReplyToPostId))
            {
                 var rp = await _unitOfWork.Posts.Query().FirstOrDefaultAsync(p => p.Tid == request.ReplyToPostId || p.Uri == request.ReplyToPostId);
                 if (rp != null) replyToPostId = rp.Id;
                 else if (request.ReplyToPostId.StartsWith("at://"))
                 {
                     var ingested = await IngestRemotePostAsync(request.ReplyToPostId);
                     if (ingested != null) replyToPostId = ingested.Id;
                 }
            }

            Guid? rootPostId = Guid.TryParse(request.RootPostId, out var rootid) ? rootid : null;
            if (rootPostId == Guid.Empty) rootPostId = null;
            if (rootPostId == null && !string.IsNullOrEmpty(request.RootPostId))
            {
                 var rp = await _unitOfWork.Posts.Query().FirstOrDefaultAsync(p => p.Tid == request.RootPostId || p.Uri == request.RootPostId);
                 if (rp != null) rootPostId = rp.Id;
                 else if (request.RootPostId.StartsWith("at://"))
                 {
                     var ingested = await IngestRemotePostAsync(request.RootPostId);
                     if (ingested != null) rootPostId = ingested.Id;
                 }
            }

            // FALLBACK: If this is a direct reply to a root, use replyToPostId as rootPostId
            if (rootPostId == null && replyToPostId != null)
            {
                rootPostId = replyToPostId;
            }

            Guid? quotePostId = Guid.TryParse(request.QuotePostId, out var qid) ? qid : null;
            if (quotePostId == Guid.Empty) quotePostId = null;
            if (quotePostId == null && !string.IsNullOrEmpty(request.QuotePostId))
            {
                 var qp = await _unitOfWork.Posts.Query().FirstOrDefaultAsync(p => p.Tid == request.QuotePostId || p.Uri == request.QuotePostId);
                 if (qp != null) quotePostId = qp.Id;
                 else if (request.QuotePostId.StartsWith("at://"))
                 {
                     var ingested = await IngestRemotePostAsync(request.QuotePostId);
                     if (ingested != null) quotePostId = ingested.Id;
                 }
            }

            var post = new Post
            {
                Id = Guid.NewGuid(),
                Tid = tid,
                Uri = uriStr,
                AuthorId = userId,
                Content = request.Content,
                CreatedAt = DateTime.UtcNow,
                ReplyToPostId = replyToPostId,
                RootPostId = rootPostId,
                QuotePostId = quotePostId,
                LikesCount = 0,
                RepostsCount = 0,
                RepliesCount = 0,
                QuotesCount = 0,
                BookmarksCount = 0,
                IsDeleted = false,
                ReplyRestriction = replyRestriction,
                AllowQuotes = allowQuotes,
                Language = language
            };

            if (!string.IsNullOrEmpty(request.GifUrl))
            {
                post.PostMedia.Add(new PostMedium
                {
                    Id = Guid.NewGuid(),
                    PostId = post.Id,
                    Type = "gif",
                    Url = request.GifUrl,
                    CreatedAt = DateTime.UtcNow
                });
            }

        // Media Validation
        if (request.Images != null && request.Images.Count > 4)
        {
            throw new Exception("Maximum 4 images per post.");
        }
        if (request.Video != null && request.Video.Length > 100 * 1024 * 1024)
        {
            throw new Exception("Video file size exceeds 100MB limit.");
        }

        if (request.Images != null && request.Images.Any())
        {
            for (int i = 0; i < request.Images.Count; i++)
            {
                var file = request.Images[i];
                if (file == null || file.Length == 0) continue;
                var altText = request.AltTexts != null && i < request.AltTexts.Count ? request.AltTexts[i] : null;
                var (imagePath, imageCid, thumbPath) = await SaveFileAsync(file, "posts");
                post.PostMedia.Add(new PostMedium
                {
                    Id = Guid.NewGuid(),
                    PostId = post.Id,
                    Type = "image",
                    Url = imagePath,
                    Cid = imageCid,
                    AltText = altText,
                    ThumbnailUrl = thumbPath,
                    Position = i,
                    CreatedAt = DateTime.UtcNow
                });
            }
        }
        else if (request.PreUploadedImageUrls != null && request.PreUploadedImageUrls.Any())
        {
             for (int i = 0; i < request.PreUploadedImageUrls.Count; i++)
             {
                 var altText = request.PreUploadedAltTexts != null && i < request.PreUploadedAltTexts.Count ? request.PreUploadedAltTexts[i] : null;
                 post.PostMedia.Add(new PostMedium
                 {
                     Id = Guid.NewGuid(),
                     PostId = post.Id,
                     Type = "image",
                     Url = request.PreUploadedImageUrls[i],
                     AltText = altText,
                     Position = i,
                     CreatedAt = DateTime.UtcNow
                 });
             }
        }

        if (request.Video != null)
        {
            var (videoPath, videoCid, _) = await SaveFileAsync(request.Video, "posts");
            post.PostMedia.Add(new PostMedium
            {
                Id = Guid.NewGuid(),
                PostId = post.Id,
                Type = "video",
                Url = videoPath,
                Cid = videoCid,
                CreatedAt = DateTime.UtcNow
            });
        }
        else if (!string.IsNullOrEmpty(request.PreUploadedVideoUrl))
        {
            post.PostMedia.Add(new PostMedium
            {
                Id = Guid.NewGuid(),
                PostId = post.Id,
                Type = "video",
                Url = request.PreUploadedVideoUrl,
                CreatedAt = DateTime.UtcNow
            });
        }

        if (!string.IsNullOrEmpty(request.Content))
        {
            // Use provided preview if available, otherwise fetch
            if (!string.IsNullOrEmpty(request.LinkPreviewUrl))
            {
                string domain = request.LinkPreviewDomain ?? "unknown";
                try
                {
                    if (Uri.TryCreate(request.LinkPreviewUrl, UriKind.Absolute, out var uri))
                    {
                        domain = request.LinkPreviewDomain ?? uri.Host.Replace("www.", "");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[CreatePostAsync] Error parsing LinkPreviewUrl URI: {ex.Message}");
                }

                post.LinkPreview = new LinkPreview
                {
                    Id = Guid.NewGuid(),
                    PostId = post.Id,
                    Url = request.LinkPreviewUrl,
                    Title = request.LinkPreviewTitle,
                    Description = request.LinkPreviewDescription,
                    Image = request.LinkPreviewImage,
                    Domain = domain,
                    CreatedAt = DateTime.UtcNow
                };
            }
            else
            {
                var linkPreview = await _linkService.GetLinkPreviewAsync(request.Content);
                if (linkPreview != null)
                {
                    linkPreview.PostId = post.Id;
                    post.LinkPreview = linkPreview;
                }
            }
        }

        // Automatic Categorization (AI Sort)
        var matchedInterestIds = await _categorizationService.CategorizePostAsync(request.Content ?? "", post.PostMedia.Select(m => m.Url).ToList());
        if (matchedInterestIds.Any())
        {
            var interests = await _unitOfWork.Interests.Query()
                .Where(i => matchedInterestIds.Contains(i.Id))
                .ToListAsync();
            
            foreach (var interest in interests)
            {
                post.Interests.Add(interest);
            }
        }

        // Tag Handling (#hashtags)
        var hashtags = Regex.Matches(request.Content ?? "", @"#(\w+)")
            .Cast<Match>()
            .Select(m => m.Groups[1].Value.ToLower())
            .Distinct()
            .ToList();

        foreach (var tag in hashtags)
        {
            var hashtag = await _unitOfWork.Hashtags.Query().FirstOrDefaultAsync(h => h.Slug == tag);
            if (hashtag == null)
            {
                hashtag = new Hashtag
                {
                    Name = tag.Substring(0, 1).ToUpper() + tag.Substring(1),
                    Slug = tag,
                    PostsCount = 1,
                    CreatedAt = DateTime.UtcNow
                };
                await _unitOfWork.Hashtags.AddAsync(hashtag);
            }
            else
            {
                hashtag.PostsCount = (hashtag.PostsCount ?? 0) + 1;
                _unitOfWork.Hashtags.Update(hashtag);
            }
            
            if (!post.Hashtags.Any(h => h.Id == hashtag.Id))
            {
                post.Hashtags.Add(hashtag);
            }
        }

        await _unitOfWork.Posts.AddAsync(post);
        
        // Update User PostsCount
        author = await _unitOfWork.Users.GetByIdAsync(userId);
        if (author != null)
        {
            author.PostsCount = (author.PostsCount ?? 0) + 1;
            _unitOfWork.Users.Update(author);
        }
        
        Notification? replyNotification = null;
        if (replyToPostId.HasValue)
        {
            var parentPost = await _unitOfWork.Posts.Query()
                .Include(p => p.Author)
                .FirstOrDefaultAsync(p => p.Id == replyToPostId.Value);

            if (parentPost != null)
            {
                // Check if blocked
                var isBlocked = await _unitOfWork.Blocks.Query()
                    .AnyAsync(b => (b.UserId == parentPost.AuthorId && b.BlockedUserId == userId) || 
                                   (b.UserId == userId && b.BlockedUserId == parentPost.AuthorId));
                if (isBlocked)
                {
                    throw new Exception("Interaction blocked.");
                }

                // Enforce Reply Restrictions
                var restriction = parentPost.ReplyRestriction?.ToLower()?.Trim() ?? "anyone";
                
                if (!string.Equals(restriction, "anyone", StringComparison.OrdinalIgnoreCase) && parentPost.AuthorId != userId)
                {
                    bool canReply = false;

                    if (restriction == "none" || restriction == "no_one")
                    {
                        canReply = false;
                    }
                    else if (restriction == "followed")
                    {
                        // Author must follow the current user OR current user must be mentioned
                        var isFollowedByAuthor = await _unitOfWork.Follows.IsFollowingAsync(parentPost.AuthorId, userId);
                        if (isFollowedByAuthor)
                        {
                            canReply = true;
                        }
                        else
                        {
                            // Check for mention as a fallback
                            canReply = await IsUserMentionedAsync(parentPost, userId);
                        }
                    }
                    else if (restriction == "mentioned")
                    {
                        canReply = await IsUserMentionedAsync(parentPost, userId);
                    }

                    if (!canReply)
                    {
                        throw new Exception("You are not allowed to reply to this post based on the author's interaction settings.");
                    }
                }

                parentPost.RepliesCount = (parentPost.RepliesCount ?? 0) + 1;
                _unitOfWork.Posts.Update(parentPost);

                if (parentPost.AuthorId != userId && await ShouldCreateNotificationAsync(parentPost.AuthorId, "reply"))
                {
                    replyNotification = new Notification
                    {
                        Id = Guid.NewGuid(),
                        Tid = GenerateTid(),
                        Type = "reply",
                        SenderId = userId,
                        RecipientId = parentPost.AuthorId,
                        PostId = post.Id,
                        IsRead = false,
                        CreatedAt = DateTime.UtcNow,
                        IsDeleted = false
                    };
                    await _unitOfWork.Notifications.AddAsync(replyNotification);
                }
            }
        }

        if (quotePostId.HasValue)
        {
            var quotedPost = await _unitOfWork.Posts.GetByIdAsync(quotePostId.Value);
            if (quotedPost != null)
            {
                quotedPost.QuotesCount = (quotedPost.QuotesCount ?? 0) + 1;
                _unitOfWork.Posts.Update(quotedPost);

                if (quotedPost.AuthorId != userId && await ShouldCreateNotificationAsync(quotedPost.AuthorId, "quote"))
                {
                    quoteNotification = new Notification
                    {
                        Id = Guid.NewGuid(),
                        Tid = GenerateTid(),
                        Type = "quote",
                        SenderId = userId,
                        RecipientId = quotedPost.AuthorId,
                        PostId = post.Id,
                        IsRead = false,
                        CreatedAt = DateTime.UtcNow,
                        IsDeleted = false
                    };
                    await _unitOfWork.Notifications.AddAsync(quoteNotification);
                }
            }
        }

        await _unitOfWork.CompleteAsync();

        // --- Phase 3: AT Protocol Proxy (Fereration) ---
        try
        {
            var authorUser = await _unitOfWork.Users.GetByIdAsync(userId);
            if (authorUser != null && !string.IsNullOrEmpty(authorUser.Did))
            {
                var token = await _distributedCache.GetStringAsync($"BlueskyToken_{userId}");
                if (!string.IsNullOrEmpty(token))
                {
                    var postRecord = new Dictionary<string, object>
                    {
                        { "$type", "app.bsky.feed.post" },
                        { "text", post.Content ?? "" },
                        { "createdAt", post.CreatedAt?.ToString("O") ?? DateTime.UtcNow.ToString("O") }
                    };

                    if (request.Labels != null && request.Labels.Any())
                    {
                        postRecord["labels"] = new Dictionary<string, object>
                        {
                            { "$type", "com.atproto.label.defs#selfLabels" },
                            { "values", request.Labels.Select(l => new { val = l }).ToList() }
                        };
                    }

                    // 0. Facets (Mentions/Links)
                    if (!string.IsNullOrEmpty(post.Content))
                    {
                        var facets = await GetFacetsAsync(post.Content);
                        if (facets.Any()) postRecord["facets"] = facets;
                    }

                    // 1. Reply Lexicon
                    if (post.ReplyToPostId != null)
                    {
                        var parentPost = await _unitOfWork.Posts.Query().Include(p => p.Author).FirstOrDefaultAsync(p => p.Id == post.ReplyToPostId.Value);
                        
                        // Root fallback for federation
                        var effectiveRootId = post.RootPostId ?? post.ReplyToPostId;
                        var rootPost = await _unitOfWork.Posts.Query().Include(p => p.Author).FirstOrDefaultAsync(p => p.Id == effectiveRootId.Value);

                        if (parentPost != null && rootPost != null)
                        {
                            var rootUri = rootPost.Uri ?? $"at://{rootPost.Author.Did}/app.bsky.feed.post/{rootPost.Tid}";
                            var parentUri = parentPost.Uri ?? $"at://{parentPost.Author.Did}/app.bsky.feed.post/{parentPost.Tid}";
                            
                            // CRITICAL: CID must be a valid multihash, never a Tid or GUID string
                            var rootCid = rootPost.Cid;
                            var parentCid = parentPost.Cid;

                            // Resolve CIDs from Bluesky if missing or invalid (local Guid strings)
                            if (string.IsNullOrEmpty(rootCid) || !rootCid.StartsWith("bafy"))
                            {
                                try {
                                    var resolved = await GetPostByUriAsync(rootUri);
                                    if (resolved != null && !string.IsNullOrEmpty(resolved.Cid) && resolved.Cid.StartsWith("bafy"))
                                        rootCid = resolved.Cid;
                                } catch { }
                            }
                            
                            if (string.IsNullOrEmpty(parentCid) || !parentCid.StartsWith("bafy"))
                            {
                                try {
                                    var resolved = await GetPostByUriAsync(parentUri);
                                    if (resolved != null && !string.IsNullOrEmpty(resolved.Cid) && resolved.Cid.StartsWith("bafy"))
                                        parentCid = resolved.Cid;
                                } catch { }
                            }

                            if (!string.IsNullOrEmpty(rootCid) && rootCid.StartsWith("bafy") && !string.IsNullOrEmpty(parentCid) && parentCid.StartsWith("bafy"))
                            {
                                postRecord["reply"] = new Dictionary<string, object>
                                {
                                    { "root", new Dictionary<string, object> { { "uri", rootUri }, { "cid", rootCid } } },
                                    { "parent", new Dictionary<string, object> { { "uri", parentUri }, { "cid", parentCid } } }
                                };
                            }
                            else
                            {
                                _logger.LogWarning("[CreatePostAsync] Reply metadata missing or invalid CIDs for federation. RootCid={RootCid}, ParentCid={ParentCid}.", rootCid, parentCid);
                            }
                        }
                    }

                    // 2. Embed Lexicon (Media & Quotes & Links)
                    Dictionary<string, object>? embedRecord = null;
                    if (post.QuotePostId != null)
                    {
                        var quotePost = await _unitOfWork.Posts.Query().Include(p => p.Author).FirstOrDefaultAsync(p => p.Id == post.QuotePostId.Value);
                        if (quotePost != null)
                        {
                            var quoteUri = quotePost.Uri;
                            var quoteCid = quotePost.Cid;
                            
                            // HYBRID RESOLUTION: If it's a local post that was just federated, it might have Uri/Cid now
                            if (string.IsNullOrEmpty(quoteUri) || string.IsNullOrEmpty(quoteCid) || !quoteCid.StartsWith("bafy"))
                            {
                                if (!string.IsNullOrEmpty(quotePost.Author?.Did) && !string.IsNullOrEmpty(quotePost.Tid))
                                {
                                    quoteUri = $"at://{quotePost.Author.Did}/app.bsky.feed.post/{quotePost.Tid}";
                                    quoteCid = quotePost.Cid; // Use whatever CID we have
                                }
                                
                                // Final remote resolution attempt if still invalid
                                if (string.IsNullOrEmpty(quoteCid) || !quoteCid.StartsWith("bafy"))
                                {
                                    try {
                                        var resolvedUri = quoteUri ?? $"at://{quotePost.Author?.Did}/app.bsky.feed.post/{quotePost.Tid}";
                                        var resolved = await GetPostByUriAsync(resolvedUri);
                                        if (resolved != null && !string.IsNullOrEmpty(resolved.Cid) && resolved.Cid.StartsWith("bafy"))
                                        {
                                            quoteCid = resolved.Cid;
                                            quoteUri = resolved.Uri ?? resolvedUri;
                                        }
                                    } catch { }
                                }
                            }

                            if (!string.IsNullOrEmpty(quoteUri) && !string.IsNullOrEmpty(quoteCid) && quoteCid.StartsWith("bafy"))
                            {
                                embedRecord = new Dictionary<string, object>
                                {
                                    { "$type", "app.bsky.embed.record" },
                                    { "record", new Dictionary<string, object> { { "uri", quoteUri }, { "cid", quoteCid } } }
                                };
                                _logger.LogInformation("[CreatePostAsync] Attaching quote embed: {Uri}", quoteUri);
                            }
                            else
                            {
                                _logger.LogWarning("[CreatePostAsync] Could not resolve valid CID for quote post {QuoteId}. Skipping embed.", post.QuotePostId);
                            }
                        }
                    }


                        var webRoot = _environment.WebRootPath ?? "wwwroot";
                        foreach (var vid in post.PostMedia.Where(m => m.Type == "video" && !string.IsNullOrEmpty(m.Url)))
                        {
                            string fullPath = Path.Combine(webRoot, vid.Url.TrimStart('/'));
                            if (File.Exists(fullPath))
                            {
                                using var stream = File.OpenRead(fullPath);
                                string mimeType = "video/mp4"; // Standard for BlueSky
                                
                                var blobCid = await _repoManager.UploadBlobAsync(authorUser.Did, stream, mimeType);
                                if (!string.IsNullOrEmpty(blobCid))
                                {
                                    vid.Cid = blobCid;
                                    // [FIX] Update to Bluesky CDN URL
                                    vid.Url = $"https://video.bsky.app/playlist/{authorUser.Did}/{blobCid}/playlist.m3u8";
                                    vid.ThumbnailUrl = $"https://cdn.bsky.app/img/feed_thumbnail/plain/{authorUser.Did}/{blobCid}@jpeg";

                                    var videoEmbed = new Dictionary<string, object>
                                    {
                                        { "$type", "app.bsky.embed.video" },
                                        { "video", new Dictionary<string, object> { { "$type", "blob" }, { "ref", new Dictionary<string, object> { { "$link", blobCid } } }, { "mimeType", mimeType }, { "size", (int)new FileInfo(fullPath).Length } } }
                                    };
                                    
                                    // Handle thumbnail if exists
                                    if (!string.IsNullOrEmpty(vid.ThumbnailUrl))
                                    {
                                        string thumbPath = Path.Combine(webRoot, vid.ThumbnailUrl.TrimStart('/'));
                                        if (File.Exists(thumbPath))
                                        {
                                            string fileMimeType = "image/jpeg";
                                            // Handle thumbnail magic bytes safely
                                            var thumbData = await File.ReadAllBytesAsync(thumbPath);
                                            if (thumbData.Length > 2 && thumbData[0] == 0xFF && thumbData[1] == 0xD8) fileMimeType = "image/jpeg";
                                            else if (thumbData.Length > 4 && thumbData[0] == 0x89 && thumbData[1] == 0x50 && thumbData[2] == 0x4E && thumbData[3] == 0x47) fileMimeType = "image/png";
                                            else if (thumbData.Length > 4 && thumbData[0] == 0x52 && thumbData[1] == 0x49 && thumbData[2] == 0x46 && thumbData[3] == 0x46) fileMimeType = "image/webp";
                                            
                                            var thumbCid = await _repoManager.UploadBlobAsync(authorUser.Did, new MemoryStream(thumbData), fileMimeType);
                                            if (!string.IsNullOrEmpty(thumbCid))
                                            {
                                                videoEmbed["thumbnail"] = new Dictionary<string, object> { { "$type", "blob" }, { "ref", new Dictionary<string, object> { { "$link", thumbCid } } }, { "mimeType", fileMimeType }, { "size", thumbData.Length } };
                                            }
                                        }
                                    }

                                    if (embedRecord != null && embedRecord["$type"].ToString() == "app.bsky.embed.record")
                                        embedRecord = new Dictionary<string, object> { { "$type", "app.bsky.embed.recordWithMedia" }, { "record", embedRecord }, { "media", videoEmbed } };
                                    else embedRecord = videoEmbed;
                                }
                            }
                        }

                    if (post.PostMedia.Any(m => m.Type == "image"))
                    {
                        var images = new List<Dictionary<string, object>>();
                        foreach (var img in post.PostMedia.Where(m => m.Type == "image" && !string.IsNullOrEmpty(m.Url)))
                        {
                            string fullPath = Path.Combine(webRoot, img.Url.TrimStart('/'));
                            if (File.Exists(fullPath))
                            {
                                string mimeType = img.Url.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : 
                                                 (img.Url.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ? "image/gif" : 
                                                 (img.Url.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ? "image/webp" : "image/jpeg"));
                                
                                byte[] imgData;
                                long originalSize = new FileInfo(fullPath).Length;
                                
                                // BLUEKSY COMPRESSION: If > 900KB, compress it
                                if (originalSize > 900000 && !img.Url.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
                                {
                                    imgData = await CompressImageForBlueskyAsync(fullPath);
                                    // Dynamically determine mime type from magic bytes in case compression fell back to original
                                    if (imgData.Length > 2 && imgData[0] == 0xFF && imgData[1] == 0xD8) mimeType = "image/jpeg";
                                    else if (imgData.Length > 4 && imgData[0] == 0x89 && imgData[1] == 0x50 && imgData[2] == 0x4E && imgData[3] == 0x47) mimeType = "image/png";
                                    else if (imgData.Length > 4 && imgData[0] == 0x52 && imgData[1] == 0x49 && imgData[2] == 0x46 && imgData[3] == 0x46) mimeType = "image/webp";
                                    _logger.LogInformation("[CreatePostAsync] Compressed image {Url} from {Old} to {New} bytes", img.Url, originalSize, imgData.Length);
                                }
                                else
                                {
                                    imgData = await File.ReadAllBytesAsync(fullPath);
                                }

                                if (imgData != null && imgData.Length > 0)
                                {
                                    // NO MATTER WHAT HAPPENED BEFORE, WE TRUST ONLY THE RAW MATHEMATICAL MAGIC BYTES:
                                    if (imgData.Length > 2 && imgData[0] == 0xFF && imgData[1] == 0xD8) mimeType = "image/jpeg";
                                    else if (imgData.Length > 4 && imgData[0] == 0x89 && imgData[1] == 0x50 && imgData[2] == 0x4E && imgData[3] == 0x47) mimeType = "image/png";
                                    else if (imgData.Length > 4 && imgData[0] == 0x52 && imgData[1] == 0x49 && imgData[2] == 0x46 && imgData[3] == 0x46) mimeType = "image/webp";
                                    else mimeType = "image/jpeg"; // Final fallback
                                    
                                    using var stream = new MemoryStream(imgData);
                                    var blobCid = await _repoManager.UploadBlobAsync(authorUser.Did, stream, mimeType);
                                    if (!string.IsNullOrEmpty(blobCid))
                                    {
                                        img.Cid = blobCid;
                                        // [FIX] Update to Bluesky CDN URL
                                        img.Url = $"https://cdn.bsky.app/img/feed_fullsize/plain/{authorUser.Did}/{blobCid}@jpeg";
                                        img.ThumbnailUrl = $"https://cdn.bsky.app/img/feed_thumbnail/plain/{authorUser.Did}/{blobCid}@jpeg";

                                        images.Add(new Dictionary<string, object> {
                                            { "alt", img.AltText ?? "" },
                                            { "image", new Dictionary<string, object> { { "$type", "blob" }, { "ref", new Dictionary<string, object> { { "$link", blobCid } } }, { "mimeType", mimeType ?? "image/jpeg" }, { "size", imgData.Length } } }
                                        });
                                    }
                                }
                            }
                        }
                        if (images.Any())
                        {
                            var imageEmbed = new Dictionary<string, object> { { "$type", "app.bsky.embed.images" }, { "images", images } };
                            if (embedRecord != null && embedRecord.ContainsKey("$type") && (embedRecord["$type"].ToString() == "app.bsky.embed.record" || embedRecord["$type"].ToString() == "app.bsky.embed.video"))
                            {
                                if (embedRecord["$type"].ToString() == "app.bsky.embed.record")
                                    embedRecord = new Dictionary<string, object> { { "$type", "app.bsky.embed.recordWithMedia" }, { "record", embedRecord }, { "media", imageEmbed } };
                            }
                            else embedRecord = imageEmbed;
                        }

                    }

                    if (post.LinkPreview != null && embedRecord == null)
                    {
                        var externalData = new Dictionary<string, object> 
                        { 
                            { "uri", post.LinkPreview.Url }, 
                            { "title", post.LinkPreview.Title ?? "" }, 
                            { "description", post.LinkPreview.Description ?? "" } 
                        };

                        // PROXIED THUMBNAIL: If we have a preview image, upload it to Bluesky
                        if (!string.IsNullOrEmpty(post.LinkPreview.Image))
                        {
                            try
                            {
                                using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                                var imageBytes = await httpClient.GetByteArrayAsync(post.LinkPreview.Image);
                                
                                // Compress thumbnail too if needed
                                if (imageBytes.Length > 900000)
                                {
                                    using var inStream = new MemoryStream(imageBytes);
                                    using var image = await Image.LoadAsync(inStream);
                                    image.Mutate(x => x.Resize(new ResizeOptions { Size = new Size(800, 800), Mode = ResizeMode.Max }));
                                    using var outStream = new MemoryStream();
                                    await image.SaveAsJpegAsync(outStream, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 75 });
                                    imageBytes = outStream.ToArray();
                                }

                                string mimeType = "image/jpeg";
                                if (imageBytes.Length > 2 && imageBytes[0] == 0xFF && imageBytes[1] == 0xD8) mimeType = "image/jpeg";
                                else if (imageBytes.Length > 4 && imageBytes[0] == 0x89 && imageBytes[1] == 0x50 && imageBytes[2] == 0x4E && imageBytes[3] == 0x47) mimeType = "image/png";
                                else if (imageBytes.Length > 4 && imageBytes[0] == 0x52 && imageBytes[1] == 0x49 && imageBytes[2] == 0x46 && imageBytes[3] == 0x46) mimeType = "image/webp";

                                using var stream = new MemoryStream(imageBytes);
                                var blobCid = await _repoManager.UploadBlobAsync(authorUser.Did, stream, mimeType);
                                if (!string.IsNullOrEmpty(blobCid))
                                {
                                    externalData["thumb"] = new Dictionary<string, object> {
                                        { "$type", "blob" },
                                        { "ref", new Dictionary<string, object> { { "$link", blobCid } } },
                                        { "mimeType", mimeType },
                                        { "size", imageBytes.Length }
                                    };
                                }
                            }
                            catch (Exception ex)
                            {
                                _logger.LogWarning("[CreatePostAsync] Failed to proxy link preview thumbnail: {Err}", ex.Message);
                            }
                        }

                        embedRecord = new Dictionary<string, object> { { "$type", "app.bsky.embed.external" }, { "external", externalData } };
                    }

                    if (embedRecord != null) postRecord["embed"] = embedRecord;

                    // 3. Create Record on Bluesky PDS
                    var result = await _xrpcProxy.ProxyRequestAsync(
                        authorUser.Did,
                        "com.atproto.repo.createRecord",
                        new Dictionary<string, string?>(),
                        token,
                        "POST",
                        new { repo = authorUser.Did, collection = "app.bsky.feed.post", record = postRecord },
                        userId
                    );

                    // If the request failed AND we had a quote embed, retry without it
                    // This prevents a bad quote CID/URI from rolling back the entire post
                    if (!result.Success && postRecord.ContainsKey("embed") && 
                        postRecord["embed"] is Dictionary<string, object> embedObj && 
                        embedObj.ContainsKey("$type") && 
                        embedObj["$type"]?.ToString()?.Contains("record") == true)
                    {
                        _logger.LogWarning("[CreatePostAsync] Federation with quote embed failed ({Status}: {Error}). Retrying without embed.", result.StatusCode, result.Content);
                        postRecord.Remove("embed");
                        result = await _xrpcProxy.ProxyRequestAsync(
                            authorUser.Did,
                            "com.atproto.repo.createRecord",
                            new Dictionary<string, string?>(),
                            token,
                            "POST",
                            new { repo = authorUser.Did, collection = "app.bsky.feed.post", record = postRecord },
                            userId
                        );
                    }

                    if (result.Success)
                    {
                        var responseBody = result.Content;
                        var json = JsonDocument.Parse(responseBody);
                         post.Uri = json.RootElement.GetProperty("uri").GetString();
                         post.Cid = json.RootElement.GetProperty("cid").GetString();
                         post.Tid = post.Uri?.Split('/').Last() ?? post.Tid;

                         // [FIX] Persist the updated Uri, Cid, and the new CDN URLs to the database
                         await _unitOfWork.CompleteAsync();

                         // Synchronize Interaction Settings to ATProto (Threadgates & Postgates)
                         if (replyRestriction != "anyone" && replyRestriction != "anybody" && !string.IsNullOrEmpty(replyRestriction))
                         {
                             var threadgateRules = new List<object>();
                             if (replyRestriction == "mentioned") threadgateRules.Add(new Dictionary<string, object> { { "$type", "app.bsky.feed.threadgate#mentionRule" } });
                             else if (replyRestriction == "followed" || replyRestriction == "following") threadgateRules.Add(new Dictionary<string, object> { { "$type", "app.bsky.feed.threadgate#followingRule" } });
                             // If "no_one" or "nobody", rules remain empty list

                             var threadgateRecord = new Dictionary<string, object>
                             {
                                 { "$type", "app.bsky.feed.threadgate" },
                                 { "post", post.Uri },
                                 { "createdAt", DateTime.UtcNow.ToString("O") },
                                 { "allow", threadgateRules }
                             };

                              var tgResponse = await _xrpcProxy.ProxyRequestAsync(
                                  authorUser.Did,
                                  "com.atproto.repo.putRecord",
                                  new Dictionary<string, string?>(),
                                  token,
                                  "POST",
                                  new { repo = authorUser.Did, collection = "app.bsky.feed.threadgate", rkey = post.Tid, record = threadgateRecord },
                                  userId
                              );
                                  
                              if (!tgResponse.Success)
                             {
                                 var err = tgResponse.Content;
                                 _logger.LogWarning("[CreatePostAsync] Failed to create threadgate: {Status} {Error}", tgResponse.StatusCode, err);
                             }
                         }

                         if (!allowQuotes)
                         {
                             var postgateRecord = new Dictionary<string, object>
                             {
                                 { "$type", "app.bsky.feed.postgate" },
                                 { "post", post.Uri },
                                 { "createdAt", DateTime.UtcNow.ToString("O") },
                                 { "embeddingRules", new List<object> { new Dictionary<string, object> { { "$type", "app.bsky.feed.postgate#disableRule" } } } }
                             };

                              var pgResponse = await _xrpcProxy.ProxyRequestAsync(
                                  authorUser.Did,
                                  "com.atproto.repo.putRecord",
                                  new Dictionary<string, string?>(),
                                  token,
                                  "POST",
                                  new { repo = authorUser.Did, collection = "app.bsky.feed.postgate", rkey = post.Tid, record = postgateRecord },
                                  userId
                              );
                                  
                              if (!pgResponse.Success)
                             {
                                 var err = pgResponse.Content;
                                 _logger.LogWarning("[CreatePostAsync] Failed to create postgate: {Status} {Error}", pgResponse.StatusCode, err);
                             }
                         }
                         
                         string successLog = $"[CreatePostAsync] SUCCESS: {post.Uri}\n";
                         await File.AppendAllTextAsync("C:\\Projects\\BlueSky\\backend\\debug_bsky.txt", successLog);
                        Console.WriteLine(successLog);

                        // [OPTIMIZATION] Index the new post in Elasticsearch for near-instant search
                        try {
                            await _searchService.IndexPostAsync(post);
                        } catch (Exception ex) {
                            _logger.LogWarning(ex, "[CreatePostAsync] Search indexing failed for post {PostId}", post.Id);
                        }
                    }
                    else
                    {
                        var error = result.Content;
                        string errorLog = $"[CreatePostAsync] FAILED: {result.StatusCode} - {error}\nPayload: {JsonSerializer.Serialize(new { repo = authorUser.Did, collection = "app.bsky.feed.post", record = postRecord })}\n";
                        await File.AppendAllTextAsync("C:\\Projects\\BlueSky\\backend\\debug_bsky.txt", errorLog);
                        Console.WriteLine(errorLog);
                        _logger.LogWarning("[CreatePostAsync] Bluesky Post Failed for user {UserId}. Status: {Status}, Error: {Error}", userId, result.StatusCode, error);

                        // ROLLBACK: Delete local post if network creation failed
                        _unitOfWork.Posts.Remove(post);
                        await _unitOfWork.CompleteAsync();
                        _logger.LogInformation("[PostService] Rolled back local post {PostId} due to network failure.", post.Id);

                        // Cleanup media even on failure to save space
                        foreach (var m in post.PostMedia)
                        {
                            if (!string.IsNullOrEmpty(m.Url))
                            {
                                string fPath = Path.Combine(_environment.WebRootPath, m.Url.TrimStart('/'));
                                if (File.Exists(fPath)) try { File.Delete(fPath); } catch { }
                            }
                        }

                        // Abort the rest of the post creation process and inform the client why it failed
                        throw new Exception($"Bluesky network post failed: {error}");
                    }
                }
                else
                {
                    await File.AppendAllTextAsync("C:\\Projects\\BlueSky\\backend\\debug_bsky.txt", "[CreatePostAsync] NO TOKEN found for user\n");
                }
            }
        }
        catch (Exception ex)
        {
            string exLog = $"[CreatePostAsync] EXCEPTION: {ex.Message}\n{ex.StackTrace}\n";
            await File.AppendAllTextAsync("C:\\Projects\\BlueSky\\backend\\debug_bsky.txt", exLog);
            Console.WriteLine(exLog);
            throw; // Actually abort the request!
        }

        // Detect Mentions
        var mentions = Regex.Matches(request.Content ?? "", @"@(\w+)")
            .Cast<Match>()
            .Select(m => m.Groups[1].Value.ToLower())
            .Distinct()
            .ToList();

        var notificationTasks = new List<Task>();
        foreach (var handle in mentions)
        {
            var mentionedUser = await _unitOfWork.Users.GetByHandleAsync($"{handle}.bsky.social");
            if (mentionedUser != null && mentionedUser.Id != userId && await ShouldCreateNotificationAsync(mentionedUser.Id, "mention"))
            {
                var mentionNotification = new Notification
                {
                    Id = Guid.NewGuid(),
                    Tid = GenerateTid(),
                    Type = "mention",
                    SenderId = userId,
                    RecipientId = mentionedUser.Id,
                    PostId = post.Id,
                    IsRead = false,
                    CreatedAt = DateTime.UtcNow,
                    IsDeleted = false
                };
                await _unitOfWork.Notifications.AddAsync(mentionNotification);
                await _unitOfWork.CompleteAsync();
                notificationTasks.Add(SendNotificationAsync(mentionNotification.Id));
            }
        }

        if (replyNotification != null) notificationTasks.Add(SendNotificationAsync(replyNotification.Id));
        if (quoteNotification != null) notificationTasks.Add(SendNotificationAsync(quoteNotification.Id));
        
        if (notificationTasks.Any()) await Task.WhenAll(notificationTasks);

        // Invalidate ALL user post-type caches so replies/posts/media tabs refresh
        var cacheTasks = new List<Task>
        {
            _cacheService.RemoveAsync($"user:{userId}:timeline"),
            _distributedCache.RemoveAsync($"BlueskyTimeline_{userId}"),
            _distributedCache.RemoveAsync($"BlueskyUserPosts_{author.Handle}_posts"),
            _distributedCache.RemoveAsync($"BlueskyUserPosts_{author.Did}_posts"),
            _distributedCache.RemoveAsync($"BlueskyUserPosts_{author.Handle}_replies"),
            _distributedCache.RemoveAsync($"BlueskyUserPosts_{author.Did}_replies"),
            _distributedCache.RemoveAsync($"BlueskyUserPosts_{author.Handle}_media"),
            _distributedCache.RemoveAsync($"BlueskyUserPosts_{author.Did}_media"),
            _cacheService.RemoveAsync($"user:{userId}:posts:posts:0:20:v2"),
            _cacheService.RemoveAsync($"user:{userId}:posts:posts:0:30:v2"),
            _cacheService.RemoveAsync($"user:{userId}:posts:replies:0:20:v2"),
            _cacheService.RemoveAsync($"user:{userId}:posts:replies:0:30:v2"),
            _cacheService.RemoveAsync($"user:{userId}:posts:media:0:20:v2"),
            _cacheService.RemoveAsync($"user:{userId}:posts:media:0:30:v2"),
            _cacheService.RemoveAsync($"user:{userId}:posts:likes:0:20:v2"),
            _cacheService.RemoveAsync($"user:{userId}:posts:likes:0:30:v2")
        };
        
        // Invalidate parent/root/quote post caches to update counts (RepliesCount, QuotesCount)
        if (replyToPostId.HasValue) cacheTasks.Add(_cacheService.RemoveAsync($"post:{replyToPostId.Value}"));
        if (rootPostId.HasValue) cacheTasks.Add(_cacheService.RemoveAsync($"post:{rootPostId.Value}"));
        if (quotePostId.HasValue) cacheTasks.Add(_cacheService.RemoveAsync($"post:{quotePostId.Value}"));

        await Task.WhenAll(cacheTasks);

        // Refresh to get Author and Media, and Reply info for the DTO
        var savedPost = await _unitOfWork.Posts.Query()
            .Include(p => p.Author)
            .Include(p => p.PostMedia)
            .Include(p => p.LinkPreview)
            .Include(p => p.Hashtags)
            .Include(p => p.Interests)
            .Include(p => p.ReplyToPost).ThenInclude(rp => rp!.Author)
            .Include(p => p.QuotePost).ThenInclude(qp => qp!.Author)
            .Include(p => p.QuotePost).ThenInclude(qp => qp!.PostMedia)
            .Include(p => p.QuotePost).ThenInclude(qp => qp!.LinkPreview)
            .AsSplitQuery()
            .FirstOrDefaultAsync(p => p.Id == post.Id);

        // Index in Elasticsearch
        if (savedPost != null)
        {
            try
            {
                await _searchService.IndexPostAsync(savedPost);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[PostService] Search indexing failed for post {PostId} during creation", savedPost.Id);
            }
        }

            // Broadcast Real-time Updates for parents
            var timestamp = DateTime.UtcNow;
            if (replyToPostId.HasValue)
            {
                var parent = await _unitOfWork.Posts.GetByIdAsync(replyToPostId.Value);
                if (parent != null)
                {
                    await _postHubContext.Clients.Group($"post-{parent.Id}").SendAsync("UpdatePostStats", new 
                    { 
                        postId = parent.Id, 
                        uri = parent.Uri,
                        likesCount = parent.LikesCount,
                        repostsCount = parent.RepostsCount,
                        bookmarksCount = parent.BookmarksCount,
                        repliesCount = parent.RepliesCount,
                        quotesCount = parent.QuotesCount,
                        timestamp
                    });
                }
            }
            if (quotePostId.HasValue)
            {
                var quoted = await _unitOfWork.Posts.GetByIdAsync(quotePostId.Value);
                if (quoted != null)
                {
                    await _postHubContext.Clients.Group($"post-{quoted.Id}").SendAsync("UpdatePostStats", new 
                    { 
                        postId = quoted.Id, 
                        uri = quoted.Uri,
                        likesCount = quoted.LikesCount,
                        repostsCount = quoted.RepostsCount,
                        bookmarksCount = quoted.BookmarksCount,
                        repliesCount = quoted.RepliesCount,
                        quotesCount = quoted.QuotesCount,
                        timestamp
                    });
                }
            }

            var dto = MapToDto(savedPost!);
            await _postHubContext.Clients.All.SendAsync("NewPost", dto);
            
            // Clear author feed cache to show new post immediately
            if (author != null)
            {
                var handles = new List<string?> { author.Handle, author.Did }.Where(h => !string.IsNullOrEmpty(h)).ToList();
                var subTypes = new List<string?> { "posts", "replies", "media", "likes", null };
                
                var cacheClearTasks = new List<Task>();
                foreach (var h in handles)
                {
                    foreach (var t in subTypes)
                    {
                        cacheClearTasks.Add(Task.Run(async () => {
                            try
                            {
                                var cacheKeys = new List<string>
                                {
                                    $"BlueskyAuthorFeed_{h}_{t}_none_{Guid.Empty}",
                                    $"BlueskyAuthorFeed_{h}_{t}_none_{userId}",
                                    $"BlueskyAuthorFeed_{h}_{t}",
                                };
                                
                                foreach (var key in cacheKeys)
                                {
                                    await _distributedCache.RemoveAsync(key);
                                }
                            }
                            catch (Exception ex)
                            {
                                _logger.LogWarning(ex, "[CreatePostAsync] Failed to clear cache for author feed {Handle}", h);
                            }
                        }));
                    }
                }
                
                // Don't await to avoid blocking post creation response
                _ = Task.WhenAll(cacheClearTasks);
            }
            
            return dto;
        }
        finally
        {
            await _cacheService.ReleaseLockAsync(lockKey);
        }
    }

    public async Task<PostDto?> UpdatePostAsync(Guid userId, Guid postId, CreatePostRequest request)
    {
        if (!string.IsNullOrEmpty(request.Content) && request.Content.Length > 300)
        {
            throw new Exception("Post content exceeds 300 characters.");
        }
        Console.WriteLine($"[UpdatePostAsync] Starting update for Post {postId} by User {userId}");
        try
        {
            var post = await _unitOfWork.Posts.Query()
                .Include(p => p.PostMedia)
                .Include(p => p.LinkPreview)
                .Include(p => p.Hashtags)
                .Include(p => p.Interests)
                .FirstOrDefaultAsync(p => p.Id == postId && (p.IsDeleted == false || p.IsDeleted == null));

            Console.WriteLine($"[UpdatePostAsync] Request Info - Content: {request.Content?.Length ?? 0} chars, Images: {request.Images?.Count ?? 0}, Video: {request.Video != null}, GifUrl: {request.GifUrl}, ExistingMediaIdsToKeep: {request.ExistingMediaIdsToKeep?.Count ?? 0}");

            if (post == null)
            {
                Console.WriteLine($"[UpdatePostAsync] Post {postId} not found");
                return null;
            }
            if (post.AuthorId != userId)
            {
                Console.WriteLine($"[UpdatePostAsync] User {userId} unauthorized to edit Post {postId}");
                return null;
            }

            // --- Enforce Bluesky v1.140.0 post editing rules ---
            if (post.EditedAt.HasValue)
            {
                throw new InvalidOperationException("Posts can only be edited once.");
            }
            if (post.CreatedAt.HasValue)
            {
                var createdUtc = post.CreatedAt.Value.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(post.CreatedAt.Value, DateTimeKind.Utc)
                    : post.CreatedAt.Value.ToUniversalTime();
                if (DateTime.UtcNow - createdUtc > TimeSpan.FromMinutes(5))
                {
                    throw new InvalidOperationException("The 5-minute edit window has expired.");
                }
            }

            // Media cannot be added, removed, or swapped during edit (text & alt-text only)
            if ((request.Images != null && request.Images.Any()) ||
                request.Video != null ||
                !string.IsNullOrEmpty(request.PreUploadedVideoUrl))
            {
                throw new InvalidOperationException("Media cannot be added or replaced when editing a post.");
            }
            if (!string.IsNullOrEmpty(request.GifUrl) &&
                !post.PostMedia.Any(m => m.Type == "gif" && string.Equals(m.Url, request.GifUrl, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("Media cannot be added or replaced when editing a post.");
            }
            if (request.ExistingMediaIdsToKeep != null &&
                post.PostMedia.Any(m => !request.ExistingMediaIdsToKeep.Contains(m.Id)))
            {
                throw new InvalidOperationException("Media cannot be removed when editing a post.");
            }

            var editedAtUtc = DateTime.UtcNow;
            string? newFacetsJson = null;
            try
            {
                if (!string.IsNullOrEmpty(request.Content))
                {
                    var newFacets = await GetFacetsAsync(request.Content);
                    newFacetsJson = newFacets.Any()
                        ? System.Text.Json.JsonSerializer.Serialize(newFacets)
                        : null;
                }
            }
            catch (Exception facetEx)
            {
                _logger.LogWarning("[UpdatePostAsync] Facet regeneration failed: {Err}", facetEx.Message);
            }

            // --- Step 1: Sync edit to Bluesky PDS FIRST (atomic: never lock local post if PDS rejects) ---
            var author = await _unitOfWork.Users.GetByIdAsync(userId);
            string? remoteUpdatedCid = null;
            if (author != null && !string.IsNullOrEmpty(author.Did))
            {
                var bskyToken = await _userService.GetOrRefreshBlueskyTokenAsync(userId);
                var rkey = !string.IsNullOrEmpty(post.Uri) ? post.Uri.Split('/').LastOrDefault() : post.Tid;
                if (!string.IsNullOrEmpty(bskyToken) && !string.IsNullOrEmpty(rkey))
                {
                    var getRes = await _xrpcProxy.ProxyRequestAsync(
                        did: author.Did,
                        nsid: "com.atproto.repo.getRecord",
                        queryParams: new[]
                        {
                            new KeyValuePair<string, string?>("repo", author.Did),
                            new KeyValuePair<string, string?>("collection", "app.bsky.feed.post"),
                            new KeyValuePair<string, string?>("rkey", rkey)
                        },
                        token: bskyToken,
                        method: "GET",
                        userId: userId
                    );

                    _logger.LogInformation("[UpdatePostAsync] Remote getRecord for {Did}/{Rkey}: {Status}", author.Did, rkey, getRes.StatusCode);

                    if (getRes.Success && !string.IsNullOrWhiteSpace(getRes.Content))
                    {
                        var rootNode = System.Text.Json.Nodes.JsonNode.Parse(getRes.Content)?.AsObject();
                        var swapCid = rootNode?["cid"]?.GetValue<string>();
                        var existingRecord = rootNode?["value"]?.AsObject();

                        if (existingRecord != null)
                        {
                            existingRecord["text"] = request.Content ?? "";
                            existingRecord["editedAt"] = editedAtUtc.ToString("O");

                            if (!string.IsNullOrEmpty(newFacetsJson))
                            {
                                existingRecord["facets"] = System.Text.Json.Nodes.JsonNode.Parse(newFacetsJson);
                            }
                            else
                            {
                                existingRecord.Remove("facets");
                            }

                            // Update alt texts on existing image blobs without mutating media refs
                            var altList = request.AltTexts ?? new List<string>();
                            if (existingRecord["embed"] is System.Text.Json.Nodes.JsonObject embedObj)
                            {
                                var imgsNode = embedObj["images"] ?? embedObj["media"]?["images"];
                                if (imgsNode is System.Text.Json.Nodes.JsonArray imgsArr)
                                {
                                    for (int i = 0; i < imgsArr.Count && i < altList.Count; i++)
                                    {
                                        if (imgsArr[i] is System.Text.Json.Nodes.JsonObject imgObj)
                                        {
                                            imgObj["alt"] = altList[i] ?? "";
                                        }
                                    }
                                }
                            }

                            object BuildPutBody(System.Text.Json.Nodes.JsonObject rec) =>
                                !string.IsNullOrEmpty(swapCid)
                                    ? new
                                    {
                                        repo = author.Did,
                                        collection = "app.bsky.feed.post",
                                        rkey = rkey,
                                        swapRecord = swapCid,
                                        record = rec
                                    }
                                    : new
                                    {
                                        repo = author.Did,
                                        collection = "app.bsky.feed.post",
                                        rkey = rkey,
                                        record = rec
                                    };

                            var putRes = await _xrpcProxy.ProxyRequestAsync(
                                did: author.Did,
                                nsid: "com.atproto.repo.putRecord",
                                queryParams: Enumerable.Empty<KeyValuePair<string, string?>>(),
                                token: bskyToken,
                                method: "POST",
                                body: BuildPutBody(existingRecord),
                                userId: userId
                            );

                            // If PDS rejects the extra editedAt field strictly, retry once without editedAt
                            if (!putRes.Success && putRes.StatusCode == 400 &&
                                (putRes.Content?.Contains("editedAt", StringComparison.OrdinalIgnoreCase) == true ||
                                 putRes.Content?.Contains("InvalidRecord", StringComparison.OrdinalIgnoreCase) == true))
                            {
                                _logger.LogWarning("[UpdatePostAsync] PDS rejected editedAt ({Status}): {Body}. Retrying putRecord without editedAt.", putRes.StatusCode, putRes.Content);
                                existingRecord.Remove("editedAt");
                                putRes = await _xrpcProxy.ProxyRequestAsync(
                                    did: author.Did,
                                    nsid: "com.atproto.repo.putRecord",
                                    queryParams: Enumerable.Empty<KeyValuePair<string, string?>>(),
                                    token: bskyToken,
                                    method: "POST",
                                    body: BuildPutBody(existingRecord),
                                    userId: userId
                                );
                            }

                            if (!putRes.Success)
                            {
                                _logger.LogWarning("[UpdatePostAsync] Remote putRecord FAILED ({Status}): {Body}", putRes.StatusCode, putRes.Content);
                                throw new InvalidOperationException($"Failed to sync edit to Bluesky ({putRes.StatusCode}): {putRes.Content}");
                            }

                            _logger.LogInformation("[UpdatePostAsync] Remote putRecord succeeded for {Did}/{Rkey}", author.Did, rkey);
                            if (!string.IsNullOrWhiteSpace(putRes.Content))
                            {
                                try
                                {
                                    var putNode = System.Text.Json.Nodes.JsonNode.Parse(putRes.Content)?.AsObject();
                                    remoteUpdatedCid = putNode?["cid"]?.GetValue<string>();
                                }
                                catch { }
                            }
                        }
                    }
                    else if (getRes.StatusCode != 404)
                    {
                        _logger.LogWarning("[UpdatePostAsync] Remote getRecord FAILED ({Status}): {Body}", getRes.StatusCode, getRes.Content);
                        throw new InvalidOperationException($"Failed to fetch current post from Bluesky ({getRes.StatusCode}): {getRes.Content}");
                    }
                }
            }

            // --- Step 2: Snapshot original version into PostVersions before mutating ---
            var existingImagesOrdered = post.PostMedia
                .Where(m => m.Type == "image")
                .OrderBy(m => m.Position ?? 0)
                .ToList();
            var prevAltTexts = existingImagesOrdered.Select(m => m.AltText ?? "").ToList();
            var existingMaxVersion = await _unitOfWork.PostVersions.Query()
                .Where(v => v.PostId == post.Id)
                .Select(v => (int?)v.VersionNumber)
                .MaxAsync() ?? 0;

            var originalCreatedUtc = post.CreatedAt.HasValue
                ? (post.CreatedAt.Value.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(post.CreatedAt.Value, DateTimeKind.Utc)
                    : post.CreatedAt.Value.ToUniversalTime())
                : DateTime.UtcNow;

            await _unitOfWork.PostVersions.AddAsync(new PostVersion
            {
                Id = Guid.NewGuid(),
                PostId = post.Id,
                VersionNumber = existingMaxVersion + 1,
                Content = post.Content,
                FacetsJson = post.FacetsJson,
                AltTextsJson = existingImagesOrdered.Count > 0
                    ? System.Text.Json.JsonSerializer.Serialize(prevAltTexts)
                    : null,
                Cid = post.Cid,
                CreatedAt = originalCreatedUtc
            });

            // Update editable fields (text, facets, alt-text) and stamp EditedAt
            post.Content = request.Content;
            post.FacetsJson = newFacetsJson;
            post.EditedAt = editedAtUtc;
            if (!string.IsNullOrEmpty(remoteUpdatedCid))
            {
                post.Cid = remoteUpdatedCid;
            }
            post.Language = request.Language ?? post.Language;
            post.ReplyRestriction = request.ReplyRestriction ?? post.ReplyRestriction;
            post.AllowQuotes = request.AllowQuotes ?? post.AllowQuotes;

            // Update AltTexts for existing images only (media stays locked)
            if (request.AltTexts != null)
            {
                for (int i = 0; i < existingImagesOrdered.Count && i < request.AltTexts.Count; i++)
                {
                    existingImagesOrdered[i].AltText = request.AltTexts[i];
                }
            }

            // --- Link Preview ---
            if (!string.IsNullOrEmpty(request.LinkPreviewUrl))
            {
                string domain = request.LinkPreviewDomain ?? "unknown";
                try
                {
                    if (Uri.TryCreate(request.LinkPreviewUrl, UriKind.Absolute, out var uri))
                    {
                        domain = request.LinkPreviewDomain ?? uri.Host.Replace("www.", "");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[UpdatePostAsync] Error parsing URI: {ex.Message}");
                }

                if (post.LinkPreview != null)
                {
                    post.LinkPreview.Url = request.LinkPreviewUrl;
                    post.LinkPreview.Title = request.LinkPreviewTitle;
                    post.LinkPreview.Description = request.LinkPreviewDescription;
                    post.LinkPreview.Image = request.LinkPreviewImage;
                    post.LinkPreview.Domain = domain;
                }
                else
                {
                    post.LinkPreview = new LinkPreview
                    {
                        Id = Guid.NewGuid(),
                        PostId = post.Id,
                        Url = request.LinkPreviewUrl,
                        Title = request.LinkPreviewTitle,
                        Description = request.LinkPreviewDescription,
                        Image = request.LinkPreviewImage,
                        Domain = domain,
                        CreatedAt = DateTime.UtcNow
                    };
                }
            }
            else if (post.LinkPreview != null)
            {
                _unitOfWork.LinkPreviews.Remove(post.LinkPreview);
                post.LinkPreview = null;
            }

            // Save basic DB changes with retry logic for concurrency
            int maxRetries = 3;
            int retryCount = 0;
            bool saved = false;

            while (!saved && retryCount < maxRetries)
            {
                try
                {
                    await _unitOfWork.CompleteAsync();
                    saved = true;
                }
                catch (DbUpdateConcurrencyException ex)
                {
                    retryCount++;
                    bool handled = false;
                    foreach (var entry in ex.Entries)
                    {
                        if (entry.Entity is PostMedium pm)
                        {
                            var databaseValues = await entry.GetDatabaseValuesAsync();
                            if (databaseValues == null)
                            {
                                // Entity was already deleted in DB, detach it so EF skips it in the next attempt
                                entry.State = EntityState.Detached;
                                handled = true;
                                Console.WriteLine($"[UpdatePostAsync] Detached missing PostMedium {pm.Id} during retry {retryCount}");
                            }
                        }
                    }

                    if (!handled || retryCount >= maxRetries)
                    {
                        var sb = new StringBuilder();
                        sb.AppendLine("CONCURRENCY ERROR DETAILS:");
                        foreach (var entry in ex.Entries)
                        {
                            var dbValues = await entry.GetDatabaseValuesAsync();
                            if (dbValues == null)
                            {
                                sb.AppendLine($"- {entry.Entity.GetType().Name} (ID: {entry.Property("Id").CurrentValue}): Deleted in DB");
                            }
                            else
                            {
                                sb.AppendLine($"- {entry.Entity.GetType().Name} (ID: {entry.Property("Id").CurrentValue}): Modified in DB. Current State: {entry.State}");
                            }
                        }
                        Console.WriteLine($"[UpdatePostAsync] Fatal Concurrency Error: {sb}");
                        throw new Exception(sb.ToString(), ex);
                    }
                }
                catch (DbUpdateException ex)
                {
                    var inner = ex.InnerException?.Message ?? "No inner exception";
                    Console.WriteLine($"[UpdatePostAsync] DbUpdateException: {ex.Message}. Inner: {inner}");
                    throw new Exception($"Database update failed: {ex.Message}. Inner: {inner}", ex);
                }
            }

            // --- Phase 3: Optional Local Repo Signing (isolated so it never blocks PDS sync) ---
            try
            {
                if (author != null && !string.IsNullOrEmpty(author.Did))
                {
                    var postRecord = new Dictionary<string, object>
                    {
                        { "$type", "app.bsky.feed.post" },
                        { "text", post.Content ?? "" },
                        { "createdAt", post.CreatedAt?.ToString("O") ?? DateTime.UtcNow.ToString("O") }
                    };

                    // 0. Facets (Mentions/Links)
                    if (!string.IsNullOrEmpty(post.Content))
                    {
                        var facets = await GetFacetsAsync(post.Content);
                        if (facets.Any())
                        {
                            postRecord["facets"] = facets;
                        }
                    }

                    // 1. Reply Lexicon
                    if (post.ReplyToPostId != null && post.RootPostId != null)
                    {
                        var parentPost = await _unitOfWork.Posts.Query()
                            .Include(p => p.Author)
                            .FirstOrDefaultAsync(p => p.Id == post.ReplyToPostId.Value);

                        var rootPost = await _unitOfWork.Posts.Query()
                            .Include(p => p.Author)
                            .FirstOrDefaultAsync(p => p.Id == post.RootPostId.Value);

                        if (parentPost != null && rootPost != null)
                        {
                            var parentUri = $"at://{parentPost.Author.Did}/app.bsky.feed.post/{parentPost.Tid}";
                            var rootUri = $"at://{rootPost.Author.Did}/app.bsky.feed.post/{rootPost.Tid}";

                            postRecord["reply"] = new Dictionary<string, object>
                            {
                                { "root", new Dictionary<string, object> { { "uri", rootUri }, { "cid", rootPost.Tid } } },
                                { "parent", new Dictionary<string, object> { { "uri", parentUri }, { "cid", parentPost.Tid } } }
                            };
                        }
                    }

                    // 2. Embed Lexicon
                    Dictionary<string, object>? embedRecord = null;
                    
                    if (post.QuotePostId != null)
                    {
                        var quotePost = await _unitOfWork.Posts.Query()
                            .Include(p => p.Author)
                            .FirstOrDefaultAsync(p => p.Id == post.QuotePostId.Value);
                            
                        if (quotePost != null)
                        {
                            var quoteUri = $"at://{quotePost.Author.Did}/app.bsky.feed.post/{quotePost.Tid}";
                            embedRecord = new Dictionary<string, object>
                            {
                                { "$type", "app.bsky.embed.record" },
                                { "record", new Dictionary<string, object> { { "uri", quoteUri }, { "cid", quotePost.Tid } } }
                            };
                        }
                    }
                    
                    if (post.PostMedia.Any(m => m.Type == "image"))
                    {
                        var images = new List<Dictionary<string, object>>();
                        foreach (var img in post.PostMedia.Where(m => m.Type == "image"))
                        {
                            images.Add(new Dictionary<string, object>
                            {
                                { "alt", img.AltText ?? "" },
                                { "image", new Dictionary<string, object> { { "$type", "blob" }, { "ref", img.Id.ToString() } } }
                            });
                        }
                        
                        var imageEmbed = new Dictionary<string, object>
                        {
                            { "$type", "app.bsky.embed.images" },
                            { "images", images }
                        };
                        
                        if (embedRecord != null && embedRecord["$type"].ToString() == "app.bsky.embed.record")
                        {
                             embedRecord = new Dictionary<string, object>
                             {
                                 { "$type", "app.bsky.embed.recordWithMedia" },
                                 { "record", embedRecord },
                                 { "media", imageEmbed }
                             };
                        }
                        else
                        {
                            embedRecord = imageEmbed;
                        }
                    }
                    
                    if (post.LinkPreview != null && embedRecord == null)
                    {
                        embedRecord = new Dictionary<string, object>
                        {
                            { "$type", "app.bsky.embed.external" },
                            { "external", new Dictionary<string, object>
                                {
                                    { "uri", post.LinkPreview.Url },
                                    { "title", post.LinkPreview.Title ?? "" },
                                    { "description", post.LinkPreview.Description ?? "" }
                                }
                            }
                        };
                    }

                    if (embedRecord != null)
                    {
                        postRecord["embed"] = embedRecord;
                    }
                    // CreateRecordAsync already signs the repo internally
                    await _repoManager.CreateRecordAsync(author.Did, "app.bsky.feed.post", postRecord);
                    Console.WriteLine($"[UpdatePostAsync] Local repo updated and signed for User {userId}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[UpdatePostAsync] Phase 3 Error: {ex.Message}");
                // Don't fail the entire request if signing fails, but log it
            }

            // Automated Labeling
            await _labelingService.RunAutomatedLabelingAsync(post);

            // Invalidate caches
            await _cacheService.RemoveAsync($"post:{postId}");
            await _cacheService.RemoveAsync($"user:{userId}:timeline");
            
            // Re-fetch for DTO mapping - USE AS NO TRACKING to get clean DB state
            var savedPost = await _unitOfWork.Posts.Query()
                .AsNoTracking()
                .Include(p => p.Author)
                .Include(p => p.PostMedia)
                .Include(p => p.LinkPreview)
                .Include(p => p.Hashtags)
                .Include(p => p.Interests)
                .Include(p => p.ReplyToPost).ThenInclude(rp => rp!.Author)
                .Include(p => p.QuotePost).ThenInclude(qp => qp!.Author)
                .Include(p => p.QuotePost).ThenInclude(qp => qp!.PostMedia)
                .Include(p => p.QuotePost).ThenInclude(qp => qp!.LinkPreview)
                .AsSplitQuery()
                .FirstOrDefaultAsync(p => p.Id == postId);

            Console.WriteLine($"[UpdatePostAsync] Final re-fetch media count: {savedPost?.PostMedia.Count ?? 0}");
                
            if (savedPost == null)
            {
                Console.WriteLine("[UpdatePostAsync] Critical: Saved post not found after update");
                return null;
            }

            try
            {
                await _searchService.IndexPostAsync(savedPost);
                Console.WriteLine("[UpdatePostAsync] Post indexed");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[UpdatePostAsync] Indexing failed: {ex.Message}");
            }

            return MapToDto(savedPost);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[UpdatePostAsync] EXCEPTION: {ex}");
            throw;
        }
    }

    public async Task<PostDto?> GetPostByIdAsync(Guid postId, Guid? viewerId = null, bool bypassCache = false)
    {
        var cacheKey = $"post:{postId}";
        PostDto? postDto = null;

        if (!bypassCache)
        {
            postDto = await _cacheService.GetAsync<PostDto>(cacheKey);
        }

        if (postDto == null)
        {
            var post = await _unitOfWork.Posts.Query()
                .Include(p => p.Author)
                .Include(p => p.PostMedia)
                .Include(p => p.LinkPreview)
                .Include(p => p.ReplyToPost).ThenInclude(rp => rp!.Author)
                .Include(p => p.QuotePost).ThenInclude(qp => qp!.Author)
                .Include(p => p.QuotePost).ThenInclude(qp => qp!.PostMedia)
                .Include(p => p.QuotePost).ThenInclude(qp => qp!.LinkPreview)
                .AsSplitQuery()
                .FirstOrDefaultAsync(p => p.Id == postId && (p.IsDeleted == false || p.IsDeleted == null));

            if (post == null) return null;

            postDto = MapToDto(post);
            await _cacheService.SetAsync(cacheKey, postDto, TimeSpan.FromMinutes(30));
        }

        return (await EnrichAndFilterPostsAsync(new List<PostDto> { postDto }, viewerId ?? Guid.Empty, forceDropHidden: false, bypassRemoteCache: bypassCache)).FirstOrDefault() ?? postDto;
    }

    public async Task<IEnumerable<PostDto>> GetPostsByIdsAsync(IEnumerable<Guid> postIds, Guid? viewerId = null)
    {
        var ids = postIds.Distinct().ToList();
        if (!ids.Any()) return new List<PostDto>();

        var resultsMap = new Dictionary<Guid, PostDto>();
        var missingIds = new List<Guid>();

        foreach (var id in ids)
        {
            var cached = await _cacheService.GetAsync<PostDto>($"post:{id}");
            if (cached != null) resultsMap[id] = cached;
            else missingIds.Add(id);
        }

        if (missingIds.Any())
        {
            var dbPosts = await _unitOfWork.Posts.Query()
                .Include(p => p.Author)
                .Include(p => p.PostMedia)
                .Include(p => p.LinkPreview)
                .Include(p => p.ReplyToPost).ThenInclude(rp => rp!.Author)
                .Include(p => p.QuotePost).ThenInclude(qp => qp!.Author)
                .Include(p => p.QuotePost).ThenInclude(qp => qp!.PostMedia)
                .Include(p => p.QuotePost).ThenInclude(qp => qp!.LinkPreview)
                .AsSplitQuery()
                .Where(p => missingIds.Contains(p.Id) && (p.IsDeleted == false || p.IsDeleted == null))
                .ToListAsync();

            foreach (var post in dbPosts)
            {
                var dto = MapToDto(post);
                resultsMap[post.Id] = dto;
                await _cacheService.SetAsync($"post:{post.Id}", dto, TimeSpan.FromMinutes(30));
            }
        }

        var resultsList = ids.Where(id => resultsMap.ContainsKey(id)).Select(id => resultsMap[id]).ToList();

        if (resultsList.Any())
        {
            return await EnrichAndFilterPostsAsync(resultsList, viewerId ?? Guid.Empty, forceDropHidden: false);
        }

        return resultsList;
    }
    public async Task<PostDto?> GetPostByTidAsync(string tid, Guid? viewerId = null, bool bypassCache = false)
    {
        _logger.LogInformation("[PostService] GetPostByTidAsync: Searching for Tid/Cid/Id='{Tid}'", tid);
        
        Guid? parsedId = null;
        if (Guid.TryParse(tid, out var guid)) parsedId = guid;

        // Search by Tid, Cid, Uri suffix or the internal Id (if tid is a GUID)
        var post = await _unitOfWork.Posts.Query()
            .FirstOrDefaultAsync(p => (p.Tid == tid || p.Cid == tid || (p.Uri != null && p.Uri.EndsWith("/" + tid)) || (parsedId != null && p.Id == parsedId)) && 
                                     (p.IsDeleted == false || p.IsDeleted == null));

        if (post == null) 
        {
            _logger.LogWarning("[PostService] GetPostByTidAsync: Post with identifier '{Tid}' NOT FOUND in database. Attempting remote resolution...", tid);
            
            // If it looks like a CID or URI, try to resolve and ingest it
            if (tid.StartsWith("at://") || tid.StartsWith("bafy"))
            {
                var ingested = await GetPostByUriAsync(tid.StartsWith("at://") ? tid : $"at://{tid}", viewerId, bypassCache); // This method handles ingestion
                if (ingested != null) return ingested;
            }
            
            return null;
        }

        _logger.LogInformation("[PostService] GetPostByTidAsync: Found post {PostId} for '{Tid}'.", post.Id, tid);
        return await GetPostByIdAsync(post.Id, viewerId, bypassCache);
    }

    public async Task<List<PostDto>> GetPostsByTidsAsync(List<string> tids, Guid? viewerId = null)
    {
        if (tids == null || tids.Count == 0) return new List<PostDto>();

        _logger.LogInformation("[PostService] GetPostsByTidsAsync: Batch loading {Count} posts", tids.Count);

        // Parse any GUIDs from the TIDs list
        var parsedIds = tids.Where(tid => Guid.TryParse(tid, out _)).Select(Guid.Parse).ToList();

        // Search by Tid, Cid, Uri suffix or the internal Id (if tid is a GUID)
        var posts = await _unitOfWork.Posts.Query()
            .Include(p => p.Author)
            .Include(p => p.PostMedia)
            .Include(p => p.LinkPreview)
            .Where(p => (tids.Contains(p.Tid) || tids.Contains(p.Cid) ||
                        (p.Uri != null && tids.Any(tid => p.Uri.EndsWith("/" + tid))) ||
                        parsedIds.Contains(p.Id)) &&
                        (p.IsDeleted == false || p.IsDeleted == null))
            .ToListAsync();

        _logger.LogInformation("[PostService] GetPostsByTidsAsync: Found {FoundCount} posts out of {RequestedCount} requested", posts.Count, tids.Count);

        // Map all posts to DTOs
        var result = new List<PostDto>();
        foreach (var post in posts)
        {
            var dto = await GetPostByIdAsync(post.Id, viewerId);
            if (dto != null) result.Add(dto);
        }

        return result;
    }

    public async Task<PostDto?> GetPostByUriAsync(string uri, Guid? viewerId = null, bool bypassCache = false)
    {
        if (string.IsNullOrEmpty(uri)) return null;
        uri = NormalizeUri(uri);

        try
        {
            // 1. Format validation & Normalization
            if (!uri.StartsWith("at://", StringComparison.OrdinalIgnoreCase)) return null;
            var parts = uri.Substring(5).Split('/');
            if (parts.Length < 3) return null;

            var didOrHandle = parts[0];
            var collection = parts[1];
            var rkey = parts[2];

            // Normalize URI to DID-based if it's handle-based to ensure DB match
            string lookupUri = uri;
            if (!didOrHandle.StartsWith("did:"))
            {
                var (author, _) = await _userService.ResolveRemoteProfileAsync(didOrHandle);
                if (author != null) lookupUri = $"at://{author.Did}/{collection}/{rkey}";
            }

            // 2. Local DB Lookups FIRST (Performance optimization: resolve instantly if already ingested)
            // Match against both the provided URI and the canonical DID-based URI
            var existing = await _unitOfWork.Posts.Query()
                .Include(p => p.Author)
                .FirstOrDefaultAsync(p => p.Uri == lookupUri || p.Uri == uri);

            if (existing != null)
            {
                // [FIX] If it's a placeholder stub, don't return it directly; fall through to IngestRemotePostAsync
                bool isPlaceholder = string.IsNullOrEmpty(existing.Content) || existing.Content == "[Remote interaction...]";
                if (!isPlaceholder || (bypassCache && didOrHandle != "local"))
                {
                    if (!isPlaceholder) return await GetPostByIdAsync(existing.Id, viewerId, bypassCache);
                }
            }

            // 3. Remote ingestion ONLY if not found locally
            if (didOrHandle != "local" && collection == "app.bsky.feed.post")
            {
                var ingested = await IngestRemotePostAsync(uri);
                if (ingested != null)
                {
                    return await GetPostByIdAsync(ingested.Id, viewerId, bypassCache);
                }
            }

            // 4. Emergency fallbacks (TID search, local GUID search)
            if (didOrHandle == "local" && Guid.TryParse(rkey, out var postId))
            {
                existing = await _unitOfWork.Posts.GetByIdAsync(postId);
                if (existing != null && existing.IsDeleted != true) 
                    return await GetPostByIdAsync(existing.Id, viewerId, bypassCache);
            }

            var matchingAuthor = await _unitOfWork.Users.Query()
                .FirstOrDefaultAsync(u => u.Did == didOrHandle || u.Handle == didOrHandle);

            if (matchingAuthor != null)
            {
                existing = await _unitOfWork.Posts.Query()
                    .FirstOrDefaultAsync(p => p.Tid == rkey && p.AuthorId == matchingAuthor.Id &&
                                              (p.IsDeleted == false || p.IsDeleted == null));
                if (existing != null) return await GetPostByIdAsync(existing.Id, viewerId, bypassCache);
            }

            _logger.LogWarning("[GetPostByUriAsync] Resolving FAILED for Uri={Uri} (lookupUri={LookupUri})", uri, lookupUri);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error resolving AT-URI: {Uri}", uri);
            return null;
        }
    }

    public async Task PinPostAsync(Guid userId, string postUri)
    {
        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        if (user == null) return;

        user.PinnedPostUri = postUri;
        _unitOfWork.Users.Update(user);
        await _unitOfWork.CompleteAsync();

        try
        {
            // AT-Protocol Sync
            var post = await GetPostByUriAsync(postUri);
            if (post != null && !string.IsNullOrEmpty(post.Cid))
            {
                await SyncProfileRecordAsync(user, post.Uri, post.Cid);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to sync pinned post to ATProto for user {UserId}", userId);
        }
    }

    public async Task UnpinPostAsync(Guid userId)
    {
        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        if (user == null) return;

        user.PinnedPostUri = null;
        _unitOfWork.Users.Update(user);
        await _unitOfWork.CompleteAsync();

        try
        {
            // AT-Protocol Sync
            await SyncProfileRecordAsync(user, null, null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to sync unpinned post to ATProto for user {UserId}", userId);
        }
    }
    private async Task<Post?> IngestRemotePostAsync(string uri)
    {
        try
        {
            if (string.IsNullOrEmpty(uri) || !uri.StartsWith("at://")) return null;

            var parts = uri.Substring(5).Split('/');
            if (parts.Length < 3) return null;

            var didOrHandle = parts[0];
            var rkey = parts[2];

            // 1. Resolve author
            var (author, _) = await _userService.ResolveRemoteProfileAsync(didOrHandle);
            if (author == null) 
            {
                _logger.LogWarning("[IngestRemotePostAsync] Author resolution FAILED for {Actor}", didOrHandle);
                return null;
            }

            // Normalize URI to DID-based canonical form to avoid duplication and resolution misses
            string canonicalUri = uri;
            if (!didOrHandle.StartsWith("did:"))
            {
                canonicalUri = $"at://{author.Did}/app.bsky.feed.post/{rkey}";
            }

            // 2. Check if already exists (using canonical URI)
            var existing = await _unitOfWork.Posts.Query().FirstOrDefaultAsync(p => p.Uri == canonicalUri);
            if (existing != null && !string.IsNullOrEmpty(existing.Content))
            {
                return existing;
            }

            // 3. Fetch authoritative data from AppView
            JsonElement postData = default;
            JsonElement record = default;
            string? cid = null;
            bool success = false;
            string contentData = "";

            // [OPTIMIZATION] Parallelize Public vs Private AppView fetch to avoid sequential timeouts
            // We race them but prioritize the result from whoever finishes first with success.
            async Task<(bool, string)> FetchPublicAsync()
            {
                try {
                    using var client = _httpClientFactory.CreateClient();
                    client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone/1.0");
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3)); // Aggressive 3s timeout
                    var resp = await client.GetAsync($"https://public.api.bsky.app/xrpc/app.bsky.feed.getPostThread?uri={Uri.EscapeDataString(canonicalUri)}&depth=0", cts.Token);
                    if (resp.IsSuccessStatusCode) return (true, await resp.Content.ReadAsStringAsync());
                } catch {}
                return (false, "");
            }

            async Task<(bool, string)> FetchProxyAsync()
            {
                try {
                    var qDict = new Dictionary<string, Microsoft.Extensions.Primitives.StringValues> { { "uri", canonicalUri }, { "depth", "0" } };
                    var res = await _xrpcProxy.ProxyRequestAsync(author.Did, "app.bsky.feed.getPostThread", new QueryCollection(qDict));
                    if (res.Success) return (true, res.Content);
                } catch {}
                return (false, "");
            }

            var fetchTasks = new List<Task<(bool, string)>> { FetchPublicAsync(), FetchProxyAsync() };
            while (fetchTasks.Any())
            {
                var finished = await Task.WhenAny(fetchTasks);
                fetchTasks.Remove(finished);
                var (ok, data) = await finished;
                if (ok) {
                    contentData = data;
                    success = true;
                    break;
                }
            }

            if (success)
            {
                var doc = JsonDocument.Parse(contentData);
                if (doc.RootElement.TryGetProperty("thread", out var thread) && thread.TryGetProperty("post", out postData))
                {
                    cid = postData.GetProperty("cid").GetString();
                    record = postData.GetProperty("record");
                }
            }

            if (string.IsNullOrEmpty(cid))
            {
                _logger.LogInformation("[IngestRemotePostAsync] Failed to fetch thread for {Uri}, falling back to getRecord", canonicalUri);
                return await IngestViaGetRecordAsync(author, canonicalUri, rkey);
            }

            // 4. Final check before creation (race condition or existing stub)
            existing = await _unitOfWork.Posts.Query().FirstOrDefaultAsync(p => p.Uri == canonicalUri || p.Cid == cid);
            if (existing != null)
            {
                // [FIX] Recognize "[Remote interaction...]" as a stub that needs enrichment
                bool isStub = string.IsNullOrEmpty(existing.Tid) || 
                              string.IsNullOrEmpty(existing.Content) || 
                              existing.Content == "[Remote interaction...]";
                if (isStub)
                {
                    _logger.LogInformation("[IngestRemotePostAsync] Enriching stub post {PostId} ({Uri})", existing.Id, canonicalUri);
                    existing.Content = record.GetProperty("text").GetString();
                    existing.Tid = rkey;
                    existing.Cid = cid;
                    existing.LikesCount = postData.TryGetProperty("likeCount", out var ulc) ? ulc.GetInt32() : existing.LikesCount;
                    existing.RepostsCount = postData.TryGetProperty("repostCount", out var urc) ? urc.GetInt32() : existing.RepostsCount;
                    existing.RepliesCount = postData.TryGetProperty("replyCount", out var urpc) ? urpc.GetInt32() : existing.RepliesCount;
                    
                    if (record.TryGetProperty("createdAt", out var caProp))
                        existing.CreatedAt = DateTime.Parse(caProp.GetString() ?? DateTime.UtcNow.ToString());

                    _unitOfWork.Posts.Update(existing);
                    await _unitOfWork.CompleteAsync();
                    
                    if (postData.TryGetProperty("embed", out var embedStub))
                        await IngestEmbedsAsync(existing, embedStub, autoSave: true);
                }
                return existing;
            }

            // 4.1 Check Author Existence (Non-blocking)
            // [OPTIMIZATION] Avoid the 5s loop. We have the transient author object from ResolveRemoteProfileAsync.
            // If it's not in the DB yet, we skip the loop and proceed—EF will handle the transient insert if needed,
            // or we can rely on deterministic GUID logic.
            var dbAuthor = await _unitOfWork.Users.GetByIdAsync(author.Id);
            if (dbAuthor == null)
            {
                // [CRITICAL] If author is missing from DB but we have the transient info, 
                // it means Task.Run in ResolveRemoteProfile hasn't finished.
                // We don't wait 5s. We just use the 'author' object we have.
                _logger.LogInformation("[IngestRemotePostAsync] Author {Did} pending DB persistence. Proceeding with transient object.", author.Did);
            }

            // 5. Create new entry
            var newPost = new Post
            {
                Id = Guid.NewGuid(),
                AuthorId = author.Id,
                Content = record.GetProperty("text").GetString(),
                CreatedAt = DateTime.Parse(record.GetProperty("createdAt").GetString() ?? DateTime.UtcNow.ToString()),
                Uri = canonicalUri,
                Cid = cid,
                Tid = rkey,
                LikesCount = postData.TryGetProperty("likeCount", out var lc) ? lc.GetInt32() : 0,
                RepostsCount = postData.TryGetProperty("repostCount", out var rc) ? rc.GetInt32() : 0,
                RepliesCount = postData.TryGetProperty("replyCount", out var rpc) ? rpc.GetInt32() : 0,
                IsDeleted = false
            };

            await _unitOfWork.Posts.AddAsync(newPost);
            await _unitOfWork.CompleteAsync();

            if (postData.TryGetProperty("embed", out var embed))
                await IngestEmbedsAsync(newPost, embed, autoSave: true);

            return newPost;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error ingesting remote post: {Uri}", uri);
            return null;
        }
    }


    private async Task IngestMediaFromEmbedAsync(Guid postId, JsonElement embed)
    {
        if (embed.ValueKind == JsonValueKind.Null) return;

        string? type = embed.TryGetProperty("$type", out var t) ? t.GetString() : null;

        if (type == "app.bsky.embed.images#view" || embed.TryGetProperty("images", out _))
        {
            if (embed.TryGetProperty("images", out var imgs))
            {
                int pos = 0;
                foreach (var img in imgs.EnumerateArray())
                {
                    string thumb = img.TryGetProperty("thumb", out var th) ? th.GetString() ?? "" : "";
                    string full = img.TryGetProperty("fullsize", out var f) ? f.GetString() ?? "" : "";
                    string alt = img.TryGetProperty("alt", out var a) ? a.GetString() ?? "" : "";
                    
                    await _unitOfWork.PostMedia.AddAsync(new PostMedium
                    {
                        Id = Guid.NewGuid(),
                        PostId = postId,
                        Url = full,
                        ThumbnailUrl = thumb,
                        AltText = alt,
                        Type = "image",
                        Position = pos++,
                        CreatedAt = DateTime.UtcNow
                    });
                }
                await _unitOfWork.CompleteAsync();
            }
        }
        else if (type == "app.bsky.embed.video#view" || embed.TryGetProperty("playlist", out _))
        {
            string? vUrl = embed.TryGetProperty("playlist", out var p) ? p.GetString() : null;
            string? thumb = embed.TryGetProperty("thumbnail", out var th) ? th.GetString() : null;
            if (!string.IsNullOrEmpty(vUrl))
            {
                await _unitOfWork.PostMedia.AddAsync(new PostMedium
                {
                    Id = Guid.NewGuid(),
                    PostId = postId,
                    Url = vUrl,
                    ThumbnailUrl = thumb,
                    Type = "video",
                    Position = 0,
                    CreatedAt = DateTime.UtcNow
                });
                await _unitOfWork.CompleteAsync();
            }
        }
        else if (type == "app.bsky.embed.external#view" || embed.TryGetProperty("external", out _))
        {
            if (embed.TryGetProperty("external", out var ext))
            {
                var preview = new LinkPreview
                {
                    Id = Guid.NewGuid(),
                    PostId = postId,
                    Url = ext.TryGetProperty("uri", out var u) ? u.GetString() ?? "" : "",
                    Title = ext.TryGetProperty("title", out var ti) ? ti.GetString() ?? "" : "",
                    Description = ext.TryGetProperty("description", out var ds) ? ds.GetString() ?? "" : "",
                    Image = ext.TryGetProperty("thumb", out var thh) ? thh.GetString() : null,
                    CreatedAt = DateTime.UtcNow
                };
                if (!string.IsNullOrEmpty(preview.Url))
                {
                    try { preview.Domain = new Uri(preview.Url).Host; } catch { }
                }
                await _unitOfWork.LinkPreviews.AddAsync(preview);
                await _unitOfWork.CompleteAsync();
            }
        }
        else if (type == "app.bsky.embed.recordWithMedia#view" || embed.TryGetProperty("media", out _))
        {
            if (embed.TryGetProperty("media", out var media))
            {
                await IngestMediaFromEmbedAsync(postId, media);
            }
        }
    }

    private PostDto MapRemotePostToDto(System.Text.Json.JsonElement postData)
    {
        // Minimal mapping for remote posts
        return new PostDto
        {
            Id = Guid.Empty, // Remote posts don't have a local DB Guid
            Content = postData.GetProperty("record").GetProperty("text").GetString() ?? "",
            CreatedAt = DateTime.Parse(postData.GetProperty("record").GetProperty("createdAt").GetString() ?? DateTime.UtcNow.ToString()),
            Author = new AuthorDto
            {
                Did = postData.GetProperty("author").GetProperty("did").GetString() ?? "",
                Handle = postData.GetProperty("author").GetProperty("handle").GetString() ?? "",
                DisplayName = postData.TryGetProperty("author", out var auth) && auth.TryGetProperty("displayName", out var dn) ? dn.GetString() : null,
                AvatarUrl = postData.TryGetProperty("author", out auth) && auth.TryGetProperty("avatar", out var av) ? av.GetString() : null
            },
            Uri = postData.GetProperty("uri").GetString(),
            Cid = postData.GetProperty("cid").GetString(),
            LikesCount = postData.TryGetProperty("likeCount", out var lc) ? lc.GetInt32() : 0,
            RepostsCount = postData.TryGetProperty("repostCount", out var rc) ? rc.GetInt32() : 0,
            RepliesCount = postData.TryGetProperty("replyCount", out var rpc) ? rpc.GetInt32() : 0,
            IsLiked = postData.TryGetProperty("viewer", out var v1) && v1.TryGetProperty("like", out var l) && l.ValueKind != System.Text.Json.JsonValueKind.Null,
            IsReposted = postData.TryGetProperty("viewer", out var v2) && v2.TryGetProperty("repost", out var r) && r.ValueKind != System.Text.Json.JsonValueKind.Null,
            Viewer = new PostViewerDto
            {
                Like = postData.TryGetProperty("viewer", out var v3) && v3.TryGetProperty("like", out var vl2) && vl2.ValueKind != System.Text.Json.JsonValueKind.Null ? vl2.GetString() : null,
                Repost = postData.TryGetProperty("viewer", out var v4) && v4.TryGetProperty("repost", out var vr2) && vr2.ValueKind != System.Text.Json.JsonValueKind.Null ? vr2.GetString() : null
            }
        };
    }

    private async Task<Post?> IngestViaGetRecordAsync(User author, string uri, string rkey)
    {
        _logger.LogInformation("[IngestViaGetRecordAsync] Attempting getRecord for {Uri} via Proxy (Author: {Did})", uri, author.Did);
        try
        {
            var qDict = new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
            {
                { "repo", author.Did },
                { "collection", "app.bsky.feed.post" },
                { "rkey", rkey }
            };
            var qCollection = new QueryCollection(qDict);

            var proxyResult = await _xrpcProxy.ProxyRequestAsync(author.Did, "com.atproto.repo.getRecord", qCollection);
            if (!proxyResult.Success) 
            {
                _logger.LogWarning("[IngestViaGetRecordAsync] Proxy failed with {Status}: {Content}", proxyResult.StatusCode, proxyResult.Content);
                return null;
            }

            _logger.LogInformation("[IngestViaGetRecordAsync] Successfully fetched record data via Proxy");
            var data = System.Text.Json.JsonDocument.Parse(proxyResult.Content);
            var record = data.RootElement.GetProperty("value");
            var cid = data.RootElement.TryGetProperty("cid", out var c) ? c.GetString() : null;

            var existing = await _unitOfWork.Posts.Query().FirstOrDefaultAsync(p => p.Uri == uri || (cid != null && p.Cid == cid));
            if (existing != null)
            {
                // If the post exists but is a stub (missing Tid or Content), update it with authoritative data
                bool isStub = string.IsNullOrEmpty(existing.Tid) || 
                              string.IsNullOrEmpty(existing.Content) || 
                              existing.Content == "[Remote interaction...]";
                if (isStub)
                {
                    _logger.LogInformation("[IngestViaGetRecordAsync] Enriching existing stub post {PostId} (Uri: {Uri}) with authoritative metadata", existing.Id, uri);
                    existing.Content = record.GetProperty("text").GetString();
                    existing.Tid = rkey;
                    existing.Cid = cid;
                    
                    if (record.TryGetProperty("createdAt", out var caProp))
                        existing.CreatedAt = DateTime.Parse(caProp.GetString() ?? DateTime.UtcNow.ToString());

                    _unitOfWork.Posts.Update(existing);
                    await _unitOfWork.CompleteAsync();
                    
                    // Also ingest embeds for the newly enriched stub
                    if (record.TryGetProperty("embed", out var embedStub))
                    {
                        await IngestEmbedsAsync(existing, embedStub, autoSave: true);
                    }
                }
                return existing;
            }

            // Ensure author is persisted to DB before inserting post to avoid race condition with UserService background persist
            var dbAuthor = await _unitOfWork.Users.GetByIdAsync(author.Id);
            int retries = 0;
            while (dbAuthor == null && retries < 20) // Wait up to 2 seconds
            {
                await Task.Delay(100);
                dbAuthor = await _unitOfWork.Users.GetByIdAsync(author.Id);
                retries++;
            }
            
            if (dbAuthor == null)
            {
                _logger.LogWarning("[IngestViaGetRecordAsync] Author {Did} not persisted in time by UserService. Aborting ingestion.", author.Did);
                return null;
            }

            var newPost = new Post
            {
                Id = Guid.NewGuid(),
                AuthorId = author.Id,
                Content = record.GetProperty("text").GetString(),
                CreatedAt = DateTime.Parse(record.GetProperty("createdAt").GetString() ?? DateTime.UtcNow.ToString()),
                Uri = uri,
                Cid = cid,
                Tid = rkey,
                LikesCount = 0, // getRecord doesn't provide counts
                RepostsCount = 0,
                RepliesCount = 0,
                IsDeleted = false
            };

            await _unitOfWork.Posts.AddAsync(newPost);
            await _unitOfWork.CompleteAsync();

            // 3. Ingest Media if present
            if (record.TryGetProperty("embed", out var embed))
            {
                await IngestEmbedsAsync(newPost, embed, autoSave: true);
            }

            return newPost;
        }
        catch { return null; }
    }

    public async Task<object?> GetPostThreadV2Async(string anchor, int below, int parentHeight, string sort = "top", Guid? viewerId = null)
    {
        if (string.IsNullOrEmpty(anchor)) return null;
        try
        {
            var viewerToken = viewerId.HasValue && viewerId.Value != Guid.Empty
                ? await _distributedCache.GetStringAsync($"BlueskyToken_{viewerId.Value}")
                : null;

            string hostname = "api.bsky.app"; 
            string url = $"https://{hostname}/xrpc/app.bsky.unspecced.getPostThreadV2?anchor={Uri.EscapeDataString(anchor)}&below={below}&parentHeight={parentHeight}&sort={sort}";

            using var client = _httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone/1.0");
            if (!string.IsNullOrEmpty(viewerToken))
            {
                client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", viewerToken);
            }

            var response = await client.GetAsync(url);
            if (!response.IsSuccessStatusCode)
            {
                 _logger.LogWarning("[PostService] getPostThreadV2 failed for {Anchor}: {Status}", anchor, response.StatusCode);
                 return null;
            }

            var content = await response.Content.ReadAsStringAsync();
            var jObject = Newtonsoft.Json.Linq.JObject.Parse(content);
            
            // Map the flat V2 array back to the expected V1 tree structure for frontend compatibility
            var threadItems = jObject["items"] as Newtonsoft.Json.Linq.JArray;
            if (threadItems == null || threadItems.Count == 0) return null;

            var anchorItem = threadItems.FirstOrDefault(i => (int)(i["depth"] ?? -1) == 0);
            if (anchorItem == null) return null;

            var anchorValue = anchorItem["value"];
            if (anchorValue != null)
            {
                await InjectLocalInteractionsIntoThreadAsync(anchorValue, viewerId, includeLocalReplies: false);
            }

            // Ingest in background
            _ = Task.Run(async () => {
                try {
                    using var scope = _scopeFactory.CreateScope();
                    var bgService = scope.ServiceProvider.GetRequiredService<IPostService>();
                    await bgService.IngestThreadRecursiveAsync(jObject);
                } catch { }
            });

            var resultEnvelope = new Newtonsoft.Json.Linq.JObject
            {
                ["thread"] = anchorValue
            };
            return System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(resultEnvelope.ToString());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[PostService] GetPostThreadV2Async error for {Anchor}", anchor);
            return null;
        }
    }

    public async Task<object?> GetPostThreadAsync(string uri, int depth, int parentHeight, Guid? viewerId = null, int take = 20)
    {
        if (string.IsNullOrEmpty(uri)) return null;

        try
        {
            if (!uri.StartsWith("at://")) return null;

            var parts = uri.Substring(5).Split('/');
            if (parts.Length < 3) return null;

            var didOrHandle = parts[0];
            var collection = parts[1];
            var rkey = parts[2];

            // 1. Try Public AppView directly FIRST
            string? rawJson = null;
            if (didOrHandle != "local")
            {
                try
                {
                    var viewerToken = viewerId.HasValue && viewerId.Value != Guid.Empty
                        ? await _distributedCache.GetStringAsync($"BlueskyToken_{viewerId.Value}")
                        : null;

                    // [OPTIMIZATION] Prefer V2 (unspecced) for deep threads
                    if (depth > 2)
                    {
                        _logger.LogInformation("Using V2 AppView for deep GetPostThread: {Uri} (Depth={Depth})", uri, depth);
                        var v2Result = await GetPostThreadV2Async(uri, depth * 5, parentHeight, "top", viewerId);
                        if (v2Result != null) return v2Result;
                    }

                    using var client = _httpClientFactory.CreateClient();
                    client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone/1.0");
                    if (!string.IsNullOrEmpty(viewerToken))
                    {
                        client.DefaultRequestHeaders.Authorization =
                            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", viewerToken);
                    }

                    var response = await client.GetAsync(
                        $"https://api.bsky.app/xrpc/app.bsky.feed.getPostThread?uri={Uri.EscapeDataString(uri)}&depth={depth}&parentHeight={parentHeight}");

                    if (!response.IsSuccessStatusCode && !string.IsNullOrEmpty(viewerToken))
                    {
                        client.DefaultRequestHeaders.Authorization = null;
                        response = await client.GetAsync(
                            $"https://public.api.bsky.app/xrpc/app.bsky.feed.getPostThread?uri={Uri.EscapeDataString(uri)}&depth={depth}&parentHeight={parentHeight}");
                    }

                    if (response.IsSuccessStatusCode)
                    {
                        rawJson = await response.Content.ReadAsStringAsync();
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "AppView failed for {Uri}, falling back to Proxy/Local", uri);
                }
            }

            if (rawJson != null)
            {
                bool hasRemoteViewCount = rawJson.Contains("\"viewCount\"", StringComparison.Ordinal);
                (string? Did, bool Enabled) viewerMeta = (null, false);
                bool mightContainOwnPost = false;

                if (viewerId.HasValue && viewerId.Value != Guid.Empty)
                {
                    viewerMeta = await GetViewerViewCountMetaAsync(viewerId.Value);
                    mightContainOwnPost = !string.IsNullOrEmpty(viewerMeta.Did) &&
                                          rawJson.Contains(viewerMeta.Did, StringComparison.OrdinalIgnoreCase);
                }

                // Restore zero-overhead fast path when there is no viewCount to strip and no viewer-authored post to hydrate
                if (!hasRemoteViewCount && !mightContainOwnPost)
                {
                    return System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(rawJson);
                }

                try
                {
                    var jObject = Newtonsoft.Json.Linq.JObject.Parse(rawJson);
                    var threadNode = jObject["thread"];
                    if (threadNode != null)
                    {
                        var postNodes = new List<Newtonsoft.Json.Linq.JToken>();
                        void CollectFastNodes(Newtonsoft.Json.Linq.JToken? n)
                        {
                            if (n == null) return;
                            if (n["post"] != null) postNodes.Add(n["post"]!);
                            if (n["parent"] != null) CollectFastNodes(n["parent"]);
                            if (n["replies"] != null)
                            {
                                foreach (var r in n["replies"]!) CollectFastNodes(r);
                            }
                        }
                        CollectFastNodes(threadNode);
                        await ApplyThreadViewCountsAsync(postNodes, viewerMeta.Did, viewerMeta.Enabled, null);
                    }
                    return System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(jObject.ToString());
                }
                catch
                {
                    return System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(rawJson);
                }
            }

            // 2. Fallback to local DB or PDS Proxy if AppView fails (only if not strictly NotFound)
            if (rawJson == null)
            {
                // Try to find the post locally (needed for at://local/ or as emergency fallback)
                var post = await _unitOfWork.Posts.Query()
                    .Include(p => p.Author)
                    .Include(p => p.PostMedia)
                    .Include(p => p.LinkPreview)
                    .Include(p => p.Hashtags)
                    .Include(p => p.Interests)
                    .FirstOrDefaultAsync(p => p.Uri == uri);

                if (post == null)
                {
                    if (didOrHandle == "local" && Guid.TryParse(rkey, out var postId))
                    {
                        post = await _unitOfWork.Posts.Query()
                            .Include(p => p.Author)
                            .Include(p => p.PostMedia)
                            .Include(p => p.LinkPreview)
                            .Include(p => p.Hashtags)
                            .Include(p => p.Interests)
                            .FirstOrDefaultAsync(p => p.Id == postId && (p.IsDeleted == false || p.IsDeleted == null));
                    }
                    else
                    {
                        var matchingAuthor = await _unitOfWork.Users.Query()
                            .FirstOrDefaultAsync(u => u.Did == didOrHandle || u.Handle == didOrHandle);
                        
                        if (matchingAuthor != null)
                        {
                            post = await _unitOfWork.Posts.Query()
                                .Include(p => p.Author)
                                .Include(p => p.PostMedia)
                                .Include(p => p.LinkPreview)
                                .Include(p => p.Hashtags)
                                .Include(p => p.Interests)
                                .FirstOrDefaultAsync(p => p.Tid == rkey && p.AuthorId == matchingAuthor.Id && 
                                                          (p.IsDeleted == false || p.IsDeleted == null));
                        }

                        // TID-only fallback: if DID doesn't match any local user, try matching by TID alone
                        if (post == null && !string.IsNullOrEmpty(rkey))
                        {
                            post = await _unitOfWork.Posts.Query()
                                .Include(p => p.Author)
                                .Include(p => p.PostMedia)
                                .Include(p => p.LinkPreview)
                                .Include(p => p.Hashtags)
                                .Include(p => p.Interests)
                                .FirstOrDefaultAsync(p => p.Tid == rkey && (p.IsDeleted == false || p.IsDeleted == null));
                        }
                    }
                }

                if (post != null)
                {
                    // Sync resolution for single-thread view to avoid raw handle/DID display if not yet resolved
                    if (post.Author != null && post.Author.Did == post.Author.Handle && !string.IsNullOrEmpty(post.Author.Did))
                    {
                        _ = await _userService.ResolveRemoteProfileAsync(post.Author.Did!);
                    }

                    var postDto = MapToDto(post);
                    var enriched = await EnrichAndFilterPostsAsync(new List<PostDto> { postDto }, viewerId ?? Guid.Empty, forceDropHidden: false);
                    postDto = enriched.First();

                    // Build thread structure from local data
                    return new
                    {
                        thread = new
                        {
                            @type = "app.bsky.feed.defs#threadViewPost",
                            post = postDto,
                            replies = (await GetPostRepliesAsync(post.Id, viewerId)).Select(r => new { post = r, @type = "app.bsky.feed.defs#threadViewPost" }),
                            parent = post.ReplyToPostId.HasValue ? new { post = await GetPostByIdAsync(post.ReplyToPostId.Value, viewerId), @type = "app.bsky.feed.defs#threadViewPost" } : null
                        }
                    };
                }
            }

            // 3. Remote post PDS Proxy (handles both DID and handle) fallback
            if (rawJson == null)
            {
                string didForProxy = didOrHandle;
                var qDict = new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
                {
                    { "uri", uri },
                    { "depth", depth.ToString() },
                    { "parentHeight", parentHeight.ToString() }
                };
                var qCollection = new QueryCollection(qDict);
                var proxyResult = await _xrpcProxy.ProxyRequestAsync(didForProxy, "app.bsky.feed.getPostThread", qCollection);
                if (proxyResult.Success)
                {
                    rawJson = proxyResult.Content;
                }
            }

            if (rawJson != null)
            {
                // Inject local interactions into the remote JSON to ensure UI consistency
                try
                {
                    var jObject = Newtonsoft.Json.Linq.JObject.Parse(rawJson);
                    var threadNode = jObject["thread"];
                    if (threadNode != null)
                    {
                        // Background ingestion to populate local DB with remote replies
                        var threadNodeForIngestion = threadNode.DeepClone();
                        _ = Task.Run(async () => {
                            try {
                                using var scope = _scopeFactory.CreateScope();
                                var backgroundPostService = scope.ServiceProvider.GetRequiredService<IPostService>();
                                await backgroundPostService.IngestThreadRecursiveAsync(threadNodeForIngestion);
                            } catch (Exception ex) {
                                _logger.LogWarning(ex, "Background thread ingestion failed for {Uri}", uri);
                            }
                        });

                        await InjectLocalInteractionsIntoThreadAsync(threadNode, viewerId, includeLocalReplies: true);
                    }

                    // [NEW] Balanced truncation: prioritizes top-level replies (up to 'take'), then limited nesting
                    if (threadNode != null)
                    {
                        int topLevelCount = 0;
                        void TruncateBalanced(Newtonsoft.Json.Linq.JToken node, int depth)
                        {
                            if (node["replies"] is Newtonsoft.Json.Linq.JArray replies)
                            {
                                for (int i = 0; i < replies.Count; i++)
                                {
                                    bool isTopLevel = depth == 0;

                                    if (isTopLevel)
                                    {
                                        if (topLevelCount >= 50) // Increased from 'take' (usually 20) to 50 for better initial thread visibility
                                        {
                                            // Already have enough top-level replies
                                            while (replies.Count > i) replies.RemoveAt(replies.Count - 1);
                                            break;
                                        }
                                        topLevelCount++;
                                    }
                                    else if (i >= 2) // Limit to 2 sub-replies per level to prevent deep-thread drowning
                                    {
                                        while (replies.Count > i) replies.RemoveAt(replies.Count - 1);
                                        break;
                                    }

                                    if (depth < 3) // Prevent infinite depth in the initial "snappy" batch
                                    {
                                        TruncateBalanced(replies[i], depth + 1);
                                    }
                                    else
                                    {
                                        // Clear deep nesting for the first load
                                        if (replies[i]["replies"] != null) replies[i]["replies"] = new Newtonsoft.Json.Linq.JArray();
                                    }
                                }
                            }
                        }
                        TruncateBalanced(threadNode, 0);
                    }

                    return System.Text.Json.JsonSerializer.Deserialize<object>(jObject.ToString());
                }
                catch (Exception jsonEx)
                {
                    _logger.LogError(jsonEx, "Failed to inject local counts into JSON, returning raw proxy.");
                    return System.Text.Json.JsonSerializer.Deserialize<object>(rawJson);
                }
            }

            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting post thread: {Uri}", uri);
            return null;
        }
    }

    private async Task InjectLocalInteractionsIntoThreadAsync(Newtonsoft.Json.Linq.JToken threadNode, Guid? viewerId, bool includeLocalReplies)
    {
        if (threadNode == null) return;

        var allCids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allUris = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var postNodes = new List<Newtonsoft.Json.Linq.JToken>();
        var threadNodes = new List<Newtonsoft.Json.Linq.JToken>();

        void ExtractPosts(Newtonsoft.Json.Linq.JToken? node)
        {
            if (node == null) return;
            if (node["post"] != null)
            {
                threadNodes.Add(node);
                postNodes.Add(node["post"]!);
                var nodeUri = node["post"]!["uri"]?.ToString();
                if (!string.IsNullOrEmpty(nodeUri)) allUris.Add(nodeUri);
                var nodeCid = node["post"]!["cid"]?.ToString();
                if (!string.IsNullOrEmpty(nodeCid)) allCids.Add(nodeCid);
            }
            if (node["parent"] != null) ExtractPosts(node["parent"]);
            if (node["replies"] != null)
            {
                foreach (var reply in node["replies"]!) ExtractPosts(reply);
            }
        }

        ExtractPosts(threadNode);
        if (!allUris.Any() && !allCids.Any()) return;

        var allRkeys = allUris
            .Select(u => u.Split('/').LastOrDefault())
            .Where(rk => !string.IsNullOrEmpty(rk))
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var validTidRkeys = allRkeys
            .Where(rk => rk.Length <= 20)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var localPostRows = validTidRkeys.Count > 0
            ? await _unitOfWork.Posts.Query()
                .AsNoTracking()
                .Where(p => validTidRkeys.Contains(p.Tid))
                .Select(p => new { p.Id, p.Uri, p.Cid, p.Tid, p.BookmarksCount, p.ViewCount })
                .ToListAsync()
            : new();

        var matchedPostIds = localPostRows.Select(p => p.Id).ToHashSet();
        var nonTidUris = allUris
            .Where(u =>
            {
                var rk = u.Split('/').LastOrDefault();
                return string.IsNullOrWhiteSpace(rk) || rk.Length > 20;
            })
            .ToList();

        if (nonTidUris.Count > 0)
        {
            var byUriRows = await _unitOfWork.Posts.Query()
                .AsNoTracking()
                .Where(p => p.Uri != null && nonTidUris.Contains(p.Uri))
                .Select(p => new { p.Id, p.Uri, p.Cid, p.Tid, p.BookmarksCount, p.ViewCount })
                .ToListAsync();
            foreach (var row in byUriRows)
            {
                if (matchedPostIds.Add(row.Id))
                    localPostRows.Add(row);
            }
        }

        if (!localPostRows.Any() && allCids.Count > 0)
        {
            var cidList = allCids.ToList();
            var byCidRows = await _unitOfWork.Posts.Query()
                .AsNoTracking()
                .Where(p => p.Cid != null && cidList.Contains(p.Cid))
                .Select(p => new { p.Id, p.Uri, p.Cid, p.Tid, p.BookmarksCount, p.ViewCount })
                .ToListAsync();
            foreach (var row in byCidRows)
            {
                if (matchedPostIds.Add(row.Id))
                    localPostRows.Add(row);
            }
        }

        bool anyNodeHasViewCount = postNodes.Any(n => n is Newtonsoft.Json.Linq.JObject o && o.ContainsKey("viewCount"));
        string? viewerDid = null;
        bool viewerViewCountsEnabled = false;
        if (viewerId.HasValue && viewerId.Value != Guid.Empty)
        {
            (viewerDid, viewerViewCountsEnabled) = await GetViewerViewCountMetaAsync(viewerId.Value);
        }

        var localViewColumnByPostId = localPostRows
            .GroupBy(p => p.Id)
            .ToDictionary(g => g.Key, g => g.First().ViewCount);
        var localViewByUri = localPostRows
            .Where(p => !string.IsNullOrEmpty(p.Uri))
            .GroupBy(p => p.Uri!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().ViewCount, StringComparer.OrdinalIgnoreCase);

        if (anyNodeHasViewCount || (!string.IsNullOrEmpty(viewerDid) && viewerViewCountsEnabled))
        {
            await ApplyThreadViewCountsAsync(postNodes, viewerDid, viewerViewCountsEnabled, localViewByUri);
        }

        if (!localPostRows.Any()) return;

        var localPostsByUri = localPostRows
            .Where(p => !string.IsNullOrEmpty(p.Uri))
            .GroupBy(p => p.Uri!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
        var localPostsByCid = localPostRows
            .Where(p => !string.IsNullOrEmpty(p.Cid))
            .GroupBy(p => p.Cid!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
        var localPostsByTid = localPostRows
            .Where(p => !string.IsNullOrEmpty(p.Tid))
            .GroupBy(p => p.Tid!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
        var localBookmarkColumnByPostId = localPostRows
            .GroupBy(p => p.Id)
            .ToDictionary(g => g.Key, g => g.First().BookmarksCount);

        var postIds = localPostRows.Select(p => p.Id).Distinct().ToList();

        var localLikes = await _unitOfWork.Likes.Query()
            .AsNoTracking()
            .Where(l => postIds.Contains(l.PostId))
            .GroupBy(l => l.PostId)
            .ToDictionaryAsync(g => g.Key, g => g.Count());

        var localReposts = await _unitOfWork.Reposts.Query()
            .AsNoTracking()
            .Where(r => postIds.Contains(r.PostId))
            .GroupBy(r => r.PostId)
            .ToDictionaryAsync(g => g.Key, g => g.Count());

        var localBookmarks = await _unitOfWork.Bookmarks.Query()
            .AsNoTracking()
            .Where(b => postIds.Contains(b.PostId))
            .GroupBy(b => b.PostId)
            .ToDictionaryAsync(g => g.Key, g => g.Count());

        var localQuotesCounts = await _unitOfWork.Posts.Query()
            .AsNoTracking()
            .Where(p => p.QuotePostId != null && postIds.Contains(p.QuotePostId.Value))
            .GroupBy(p => p.QuotePostId)
            .ToDictionaryAsync(g => g.Key!.Value, g => g.Count());

        var localReplies = includeLocalReplies
            ? await _unitOfWork.Posts.Query()
                .Include(p => p.Author)
                .Include(p => p.PostMedia)
                .Include(p => p.LinkPreview)
                .Where(p => p.ReplyToPostId != null && postIds.Contains(p.ReplyToPostId.Value))
                .ToListAsync()
            : new List<Post>();

        var localRepliesCounts = includeLocalReplies
            ? localReplies.GroupBy(p => p.ReplyToPostId!.Value).ToDictionary(g => g.Key, g => g.Count())
            : await _unitOfWork.Posts.Query()
                .AsNoTracking()
                .Where(p => p.ReplyToPostId != null && postIds.Contains(p.ReplyToPostId.Value))
                .GroupBy(p => p.ReplyToPostId!.Value)
                .ToDictionaryAsync(g => g.Key, g => g.Count());

        Dictionary<Guid, string> userLikes = new();
        Dictionary<Guid, string> userReposts = new();
        HashSet<Guid> userBookmarks = new();

        if (viewerId.HasValue && viewerId.Value != Guid.Empty)
        {
            userLikes = await _unitOfWork.Likes.Query()
                .AsNoTracking()
                .Where(l => l.UserId == viewerId.Value && postIds.Contains(l.PostId))
                .ToDictionaryAsync(l => l.PostId, l => l.Uri ?? "local");

            userReposts = await _unitOfWork.Reposts.Query()
                .AsNoTracking()
                .Where(r => r.UserId == viewerId.Value && postIds.Contains(r.PostId))
                .ToDictionaryAsync(r => r.PostId, r => r.Uri ?? "local");

            var bookmarksList = await _unitOfWork.Bookmarks.Query()
                .AsNoTracking()
                .Where(b => b.UserId == viewerId.Value && postIds.Contains(b.PostId))
                .Select(b => b.PostId)
                .ToListAsync();
            userBookmarks = new HashSet<Guid>(bookmarksList);
        }

        static int ParseIntToken(Newtonsoft.Json.Linq.JToken? t) =>
            t != null && int.TryParse(t.ToString(), out int v) ? v : 0;

        foreach (var postNode in postNodes)
        {
            Guid? pid = null;
            var nodeUri = postNode["uri"]?.ToString();
            var cid = postNode["cid"]?.ToString();
            var nodeRkey = nodeUri?.Split('/').LastOrDefault();

            if ((!string.IsNullOrEmpty(nodeUri) && localPostsByUri.TryGetValue(nodeUri, out var pidByUri) && (pid = pidByUri) != null) ||
                (!string.IsNullOrEmpty(cid) && localPostsByCid.TryGetValue(cid, out var pidByCid) && (pid = pidByCid) != null) ||
                (!string.IsNullOrEmpty(nodeRkey) && localPostsByTid.TryGetValue(nodeRkey, out var pidByTid) && (pid = pidByTid) != null))
            {
                var matchedPostId = pid.Value;
                if (localLikes.TryGetValue(matchedPostId, out var llCount))
                {
                    postNode["likeCount"] = Math.Max(llCount, ParseIntToken(postNode["likeCount"]));
                }
                if (localReposts.TryGetValue(matchedPostId, out var lrCount))
                {
                    postNode["repostCount"] = Math.Max(lrCount, ParseIntToken(postNode["repostCount"]));
                }
                if (localRepliesCounts.TryGetValue(matchedPostId, out var lrplCount))
                {
                    postNode["replyCount"] = Math.Max(lrplCount, ParseIntToken(postNode["replyCount"]));
                }
                if (localQuotesCounts.TryGetValue(matchedPostId, out var lqCount))
                {
                    postNode["quoteCount"] = Math.Max(lqCount, ParseIntToken(postNode["quoteCount"]));
                }

                var bookmarkCountFromTable = localBookmarks.TryGetValue(matchedPostId, out var lbCount) ? lbCount : 0;
                var bookmarkCountFromCol = localBookmarkColumnByPostId.TryGetValue(matchedPostId, out var colCount) ? colCount : 0;
                var remoteBookmarkCount = ParseIntToken(postNode["bookmarksCount"]);
                var effectiveBookmarkCount = Math.Max(Math.Max(bookmarkCountFromTable, bookmarkCountFromCol), remoteBookmarkCount);
                if (effectiveBookmarkCount > 0)
                {
                    postNode["bookmarksCount"] = effectiveBookmarkCount;
                }

                // Refresh author-only viewCount when matched by local ID/CID/TID
                var matchedAuthorDid = postNode["author"]?["did"]?.ToString();
                if (!string.IsNullOrEmpty(viewerDid) &&
                    !string.IsNullOrEmpty(matchedAuthorDid) &&
                    string.Equals(viewerDid, matchedAuthorDid, StringComparison.OrdinalIgnoreCase) &&
                    viewerViewCountsEnabled &&
                    localViewColumnByPostId.TryGetValue(matchedPostId, out var matchedLocalViews) &&
                    matchedLocalViews > 0)
                {
                    postNode["viewCount"] = Math.Max(matchedLocalViews, ParseIntToken(postNode["viewCount"]));
                }

                if (viewerId.HasValue && viewerId.Value != Guid.Empty)
                {
                    if (postNode["viewer"] == null) postNode["viewer"] = new Newtonsoft.Json.Linq.JObject();

                    if (userLikes.TryGetValue(matchedPostId, out var lUri))
                        postNode["viewer"]!["like"] = lUri;

                    if (userReposts.TryGetValue(matchedPostId, out var rUri))
                        postNode["viewer"]!["repost"] = rUri;

                    if (userBookmarks.Contains(matchedPostId))
                        postNode["isBookmarked"] = true;
                }
            }
        }

        if (includeLocalReplies && localReplies.Any())
        {
            foreach (var threadWrapperNode in threadNodes)
            {
                var postNodeForThisThread = threadWrapperNode["post"];
                Guid? pid = null;
                var threadUri = postNodeForThisThread?["uri"]?.ToString();
                var cid = postNodeForThisThread?["cid"]?.ToString();
                var threadRkey = threadUri?.Split('/').LastOrDefault();

                if ((!string.IsNullOrEmpty(threadUri) && localPostsByUri.TryGetValue(threadUri, out var pidByUri) && (pid = pidByUri) != null) ||
                    (!string.IsNullOrEmpty(cid) && localPostsByCid.TryGetValue(cid, out var pidByCid) && (pid = pidByCid) != null) ||
                    (!string.IsNullOrEmpty(threadRkey) && localPostsByTid.TryGetValue(threadRkey, out var pidByTid) && (pid = pidByTid) != null))
                {
                    var matchedPostId = pid.Value;
                    var repliesToThis = localReplies.Where(r => r.ReplyToPostId == matchedPostId).ToList();
                    if (repliesToThis.Any())
                    {
                        if (threadWrapperNode["replies"] == null) threadWrapperNode["replies"] = new Newtonsoft.Json.Linq.JArray();
                        var existingReplyUris = threadWrapperNode["replies"]!.Select(r => r["post"]?["uri"]?.ToString()).Where(u => u != null).ToHashSet();

                        foreach (var lr in repliesToThis)
                        {
                            if (!existingReplyUris.Contains(lr.Uri))
                            {
                                var lrDto = MapToDto(lr);
                                var lrEnriched = (await EnrichAndFilterPostsAsync(new List<PostDto> { lrDto }, viewerId ?? Guid.Empty)).First();

                                var serializerSettings = new Newtonsoft.Json.JsonSerializerSettings
                                {
                                    ContractResolver = new Newtonsoft.Json.Serialization.CamelCasePropertyNamesContractResolver()
                                };
                                var lrJson = Newtonsoft.Json.Linq.JObject.FromObject(lrEnriched, Newtonsoft.Json.JsonSerializer.Create(serializerSettings));
                                var parentUriForLr = postNodeForThisThread?["uri"]?.ToString();
                                if (!string.IsNullOrEmpty(parentUriForLr))
                                {
                                    lrJson["replyToPostId"] = parentUriForLr;
                                }

                                var newNode = new Newtonsoft.Json.Linq.JObject
                                {
                                    ["post"] = lrJson,
                                    ["@type"] = "app.bsky.feed.defs#threadViewPost"
                                };
                                ((Newtonsoft.Json.Linq.JArray)threadWrapperNode["replies"]!).Add(newNode);
                            }
                        }
                    }
                }
            }
        }
    }

    public async Task FetchRemoteAuthorFeedAsync(string did, string? type = null, string? cursor = null)
    {
        try
        {
            var filter = type ?? "posts";
            _logger.LogInformation("Starting fetch for remote feed: {Did}, Type: {Type}, Cursor: {Cursor}", did, filter, cursor);

            var qDict = new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
            {
                { "actor", did },
                { "limit", "50" }
            };
            
            if (!string.IsNullOrEmpty(cursor))
            {
                qDict["cursor"] = cursor;
            }

            var remoteFilter = MapRemoteAuthorFeedFilter(type);
            if (!string.IsNullOrWhiteSpace(remoteFilter))
            {
                qDict["filter"] = remoteFilter;
            }
            var qCollection = new QueryCollection(qDict);

            var proxyResult = await _xrpcProxy.ProxyRequestAsync(did, "app.bsky.feed.getAuthorFeed", qCollection);
            
            if (proxyResult.Success)
            {
                var feedData = System.Text.Json.JsonDocument.Parse(proxyResult.Content);
                var feedItems = feedData.RootElement.GetProperty("feed");

                // Save cursor for pagination
                if (feedData.RootElement.TryGetProperty("cursor", out var cProp))
                {
                    var nextCursor = cProp.GetString();
                    if (!string.IsNullOrEmpty(nextCursor))
                    {
                        var cursorCacheKey = $"remote_feed_cursor:{did}:{filter}";
                        await _cacheService.SetAsync(cursorCacheKey, nextCursor, TimeSpan.FromHours(1));
                    }
                }

                if (feedItems.ValueKind != JsonValueKind.Array || feedItems.GetArrayLength() == 0)
                {
                    _logger.LogInformation(
                        "Remote author feed returned no items for {Did} with type {Type} and filter {Filter}",
                        did,
                        type ?? "posts",
                        remoteFilter ?? "<default>");

                    _ = await _userService.ResolveRemoteProfileAsync(did);
                    return;
                }

                var author = await _unitOfWork.Users.Query().FirstOrDefaultAsync(u => u.Did == did);
                if (author == null)
                {
                    // Create stub user for remote author
                    var actorData = feedItems[0].GetProperty("post").GetProperty("author");
                    var stubHandle = actorData.GetProperty("handle").GetString() ?? did;
                    author = new User
                    {
                        Id = Guid.NewGuid(),
                        Did = did,
                        Handle = stubHandle,
                        Username = stubHandle.Contains('.') ? stubHandle.Split('.').First() : (stubHandle.Length > 20 ? stubHandle.Substring(0, 20) : stubHandle),
                        DisplayName = actorData.TryGetProperty("displayName", out var dn) ? dn.GetString() : null,
                        AvatarUrl = actorData.TryGetProperty("avatar", out var av) ? av.GetString() : null,
                        IsVerified = true, // Assuming remote is verified if they have a feed
                        CreatedAt = DateTime.UtcNow
                    };
                    await _unitOfWork.Users.AddAsync(author);
                    await _unitOfWork.CompleteAsync();
                }

                foreach (var item in feedItems.EnumerateArray())
                {
                    var postData = item.GetProperty("post");
                    var uri = postData.GetProperty("uri").GetString();
                    var cid = postData.GetProperty("cid").GetString();
                    var tid = uri?.Split('/').Last();
                    var record = postData.GetProperty("record");

                    var postAuthorData = postData.GetProperty("author");
                    var postAuthorDid = postAuthorData.GetProperty("did").GetString();
                    
                    // Handle Reposts
                    bool isRepost = item.TryGetProperty("reason", out var reason) && 
                                   reason.TryGetProperty("$type", out var typeProp) && 
                                   typeProp.GetString() == "app.bsky.feed.defs#skeletonReasonRepost";

                    User? realAuthor = author;
                    if (isRepost || postAuthorDid != did)
                    {
                        // This post belongs to someone else (or was reposted)
                        // Ingest the real author first
                        realAuthor = await _userService.ResolveStubRemoteProfileAsync(postAuthorData, new Dictionary<string, User>());
                    }

                    if (realAuthor == null) continue;

                    Guid? replyToPostId = null;
                    Guid? rootPostId = null;
                    if (TryExtractReplyUris(record, out var parentUri, out var rootUri))
                    {
                        var parentPost = await FindOrCreateRemotePostStubAsync(parentUri);
                        replyToPostId = parentPost?.Id;

                        var rootPost = await FindOrCreateRemotePostStubAsync(rootUri ?? parentUri);
                        rootPostId = rootPost?.Id;
                    }

                    // Check if we already have the post
                    var existing = await _unitOfWork.Posts.Query().FirstOrDefaultAsync(p => p.Uri == uri || p.Cid == cid);
                    if (existing == null)
                    {
                        existing = new Post
                        {
                            Id = Guid.NewGuid(),
                            AuthorId = realAuthor.Id,
                            Content = record.GetProperty("text").GetString(),
                            CreatedAt = DateTime.Parse(record.GetProperty("createdAt").GetString() ?? DateTime.UtcNow.ToString()),
                            Uri = uri,
                            Cid = cid,
                            Tid = tid ?? GenerateTid(),
                            ReplyToPostId = replyToPostId,
                            RootPostId = rootPostId,
                            LikesCount = postData.TryGetProperty("likeCount", out var lc) ? lc.GetInt32() : 0,
                            RepostsCount = postData.TryGetProperty("repostCount", out var rc) ? rc.GetInt32() : 0,
                            RepliesCount = postData.TryGetProperty("replyCount", out var rpc) ? rpc.GetInt32() : 0,
                            IsDeleted = false,
                            FacetsJson = record.TryGetProperty("facets", out var f) ? f.ToString() : null
                        };
                        
                        if (postData.TryGetProperty("embed", out var e))
                        {
                            await IngestEmbedsAsync(existing, e, autoSave: true);
                        }
                        
                        await _unitOfWork.Posts.AddAsync(existing);
                    }
                    else
                    {
                        // Update existing post attribution if it was wrong (e.g. previously ingested as a post instead of repost)
                        if (existing.AuthorId != realAuthor.Id)
                        {
                            existing.AuthorId = realAuthor.Id;
                            _unitOfWork.Posts.Update(existing);
                        }
                    }

                    // If it's a repost, create/update the Repost record for the 'author' (the one whose feed we are fetching)
                    if (isRepost)
                    {
                        var existingRepost = await _unitOfWork.Reposts.Query()
                            .FirstOrDefaultAsync(r => r.UserId == author.Id && r.PostId == existing.Id);
                        
                        if (existingRepost == null)
                        {
                            var repost = new Repost
                            {
                                UserId = author.Id,
                                PostId = existing.Id,
                                CreatedAt = DateTime.UtcNow,
                                Uri = item.GetProperty("reason").TryGetProperty("indexedAt", out var idx) ? $"at://{author.Did}/app.bsky.feed.repost/{tid}_repost" : null
                            };
                            await _unitOfWork.Reposts.AddAsync(repost);
                        }
                    }
                }
                await _unitOfWork.CompleteAsync();
                _logger.LogInformation("Finished background fetch for remote feed: {Did}", did);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching remote author feed for {Did}", did);
        }
    }

    private static string? MapRemoteAuthorFeedFilter(string? type)
    {
        return type switch
        {
            "replies" => "posts_with_replies",
            "media" => "posts_with_media",
            "video" => "posts_with_media",
            "posts" => "posts_no_replies",
            _ => null
        };
    }

    private async Task IngestEmbedsAsync(Post post, System.Text.Json.JsonElement embed, bool autoSave = true)
    {
        try
        {
            if (!embed.TryGetProperty("$type", out var typeProp)) return;
            var type = typeProp.GetString();
            
            if (type == "app.bsky.embed.images#view")
            {
                if (embed.TryGetProperty("images", out var images))
                {
                    int pos = 0;
                    foreach (var img in images.EnumerateArray())
                    {
                        var thumb = img.GetProperty("thumb").GetString();
                        var full = img.GetProperty("fullsize").GetString();
                        var alt = img.TryGetProperty("alt", out var a) ? a.GetString() : null;

                        if (!string.IsNullOrEmpty(thumb) || !string.IsNullOrEmpty(full))
                        {
                            var medium = new PostMedium
                            {
                                Id = Guid.NewGuid(),
                                PostId = post.Id,
                                Type = "image",
                                Url = full ?? thumb!,
                                ThumbnailUrl = thumb,
                                AltText = alt,
                                Position = pos++,
                                CreatedAt = DateTime.UtcNow
                            };
                            await _unitOfWork.PostMedia.AddAsync(medium);
                        }
                    }
                }
            }
            else if (type == "app.bsky.embed.external#view")
            {
                if (embed.TryGetProperty("external", out var ext))
                {
                    var uri = ext.GetProperty("uri").GetString();
                    if (!string.IsNullOrEmpty(uri))
                    {
                        var preview = new LinkPreview
                        {
                            Id = Guid.NewGuid(),
                            PostId = post.Id,
                            Url = uri,
                            Title = ext.TryGetProperty("title", out var t) ? t.GetString() : null,
                            Description = ext.TryGetProperty("description", out var d) ? d.GetString() : null,
                            Image = ext.TryGetProperty("thumb", out var i) ? i.GetString() : null,
                            Domain = new Uri(uri).Host.Replace("www.", ""),
                            CreatedAt = DateTime.UtcNow
                        };
                        await _unitOfWork.LinkPreviews.AddAsync(preview);
                    }
                }
            }
            else if (type == "app.bsky.embed.record#view")
            {
                if (embed.TryGetProperty("record", out var rec))
                {
                    var uri = rec.TryGetProperty("uri", out var u) ? u.GetString() : null;
                    if (!string.IsNullOrEmpty(uri))
                    {
                        var quotedPost = await IngestRemotePostAsync(uri);
                        if (quotedPost != null) {
                            post.QuotePostId = quotedPost.Id;
                            post.QuotePost = quotedPost; 
                            _unitOfWork.Posts.Update(post);
                        }
                    }
                }
            }
            else if (type == "app.bsky.embed.recordWithMedia#view")
            {
                if (embed.TryGetProperty("media", out var media)) await IngestEmbedsAsync(post, media, false);
                if (embed.TryGetProperty("record", out var rec)) await IngestEmbedsAsync(post, rec, false);
            }
            else if (type == "app.bsky.embed.video#view")
            {
                if (embed.TryGetProperty("playlist", out var playlist))
                {
                    var playlistUrl = playlist.GetString();
                    var thumb = embed.TryGetProperty("thumbnail", out var th) ? th.GetString() : null;
                    var alt = embed.TryGetProperty("alt", out var a) ? a.GetString() : null;

                    if (!string.IsNullOrEmpty(playlistUrl))
                    {
                        var medium = new PostMedium
                        {
                            Id = Guid.NewGuid(),
                            PostId = post.Id,
                            Type = "video",
                            Url = playlistUrl,
                            ThumbnailUrl = thumb,
                            AltText = alt,
                            Position = 0,
                            CreatedAt = DateTime.UtcNow
                        };
                        await _unitOfWork.PostMedia.AddAsync(medium);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to ingest System.Text.Json embeds for post {Uri}", post.Uri);
        }
    }

    private async Task IngestEmbedsAsync(Post post, Newtonsoft.Json.Linq.JToken? embed, bool autoSave = true)
    {
        if (embed == null) return;
        try
        {
            var type = embed["$type"]?.ToString();
            if (type == "app.bsky.embed.images#view")
            {
                var images = embed["images"] as Newtonsoft.Json.Linq.JArray;
                if (images != null)
                {
                    int pos = 0;
                    foreach (var img in images)
                    {
                        var thumb = img["thumb"]?.ToString();
                        var full = img["fullsize"]?.ToString();
                        var alt = img["alt"]?.ToString();

                        if (!string.IsNullOrEmpty(thumb) || !string.IsNullOrEmpty(full))
                        {
                            var medium = new PostMedium
                            {
                                Id = Guid.NewGuid(),
                                PostId = post.Id,
                                Type = "image",
                                Url = full ?? thumb!,
                                ThumbnailUrl = thumb,
                                AltText = alt,
                                Position = pos++,
                                CreatedAt = DateTime.UtcNow
                            };
                            await _unitOfWork.PostMedia.AddAsync(medium);
                        }
                    }
                }
            }
            else if (type == "app.bsky.embed.external#view")
            {
                var ext = embed["external"];
                if (ext != null)
                {
                    var uri = ext["uri"]?.ToString();
                    if (!string.IsNullOrEmpty(uri))
                    {
                        var preview = new LinkPreview
                        {
                            Id = Guid.NewGuid(),
                            PostId = post.Id,
                            Url = uri,
                            Title = ext["title"]?.ToString(),
                            Description = ext["description"]?.ToString(),
                            Image = ext["thumb"]?.ToString(),
                            Domain = new Uri(uri).Host.Replace("www.", ""),
                            CreatedAt = DateTime.UtcNow
                        };
                        await _unitOfWork.LinkPreviews.AddAsync(preview);
                    }
                }
            }
            else if (type == "app.bsky.embed.video#view")
            {
                var playlist = embed["playlist"]?.ToString();
                var thumb = embed["thumbnail"]?.ToString();
                var alt = embed["alt"]?.ToString();

                if (!string.IsNullOrEmpty(playlist))
                {
                    var medium = new PostMedium
                    {
                        Id = Guid.NewGuid(),
                        PostId = post.Id,
                        Type = "video",
                        Url = playlist,
                        ThumbnailUrl = thumb,
                        AltText = alt,
                        Position = 0,
                        CreatedAt = DateTime.UtcNow
                    };
                    await _unitOfWork.PostMedia.AddAsync(medium);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to ingest Newtonsoft embeds for post {Uri}", post.Uri);
        }
    }


    public async Task ProcessRemotePostAsync(string did, string path, string cid, byte[] recordData)
    {
        try
        {
            var uri = $"at://{did}/{path}";
            var tid = path.Split('/').Last();

            // Check if post already exists locally
            var existing = await _unitOfWork.Posts.Query().AnyAsync(p => p.Uri == uri || p.Cid == cid);
            if (existing) return;

            // Decode DAG-CBOR record
            var record = CborUtils.Decode(recordData) as Dictionary<string, object>;
            if (record == null) {
                _logger.LogWarning("Firehose: Failed to decode record CBOR for {Uri}", uri);
                return;
            }

            // Find or create stub author
            var author = await _unitOfWork.Users.Query().FirstOrDefaultAsync(u => u.Did == did);
            if (author == null)
            {
                author = new User
                {
                    Id = Guid.NewGuid(),
                    Did = did,
                    Handle = did, // Placeholder handle
                    Username = did,
                    Email = $"{did}@placeholder.com", // Dummy email for remote users
                    PasswordHash = "remote",
                    Salt = "remote",
                    IsVerified = true,
                    CreatedAt = DateTime.UtcNow
                };
                await _unitOfWork.Users.AddAsync(author);
                await _unitOfWork.CompleteAsync();
                _logger.LogInformation("Firehose: Created stub user for remote DID {Did}", did);

                // Phase 35: Proactively resolve profile
                _ = Task.Run(async () => {
                    try {
                        using var scope = _scopeFactory.CreateScope();
                        var backgroundUserService = scope.ServiceProvider.GetRequiredService<IUserService>();
                        _ = await backgroundUserService.ResolveRemoteProfileAsync(did);
                    } catch (Exception ex) {
                        _logger.LogWarning(ex, "Firehose: Failed to proactively resolve profile for {Did}", did);
                    }
                });
            }
            else if (author.Handle == author.Did) // Still a stub
            {
                // Periodically retry resolution or trigger if accessed
                _ = Task.Run(async () => {
                    try {
                        using var scope = _scopeFactory.CreateScope();
                        var backgroundUserService = scope.ServiceProvider.GetRequiredService<IUserService>();
                        _ = await backgroundUserService.ResolveRemoteProfileAsync(did);
                    } catch { }
                });
            }

            string? facetsJson = null;
            if (record.TryGetValue("facets", out var facetsObj))
            {
                try {
                    facetsJson = System.Text.Json.JsonSerializer.Serialize(facetsObj);
                } catch (Exception ex) {
                    _logger.LogWarning(ex, "Firehose: Failed to serialize facets for {Uri}", uri);
                }
            }

            Guid? replyToPostId = null;
            Guid? rootPostId = null;
            if (TryExtractReplyUris(record, out var parentUri, out var rootUri))
            {
                var parentPost = await FindOrCreateRemotePostStubAsync(parentUri);
                replyToPostId = parentPost?.Id;

                var rootPost = await FindOrCreateRemotePostStubAsync(rootUri ?? parentUri);
                rootPostId = rootPost?.Id;
            }

            var newPost = new Post
            {
                Id = Guid.NewGuid(),
                AuthorId = author.Id,
                Content = record.ContainsKey("text") ? record["text"].ToString() : "" ,
                CreatedAt = record.ContainsKey("createdAt") ? DateTime.Parse(record["createdAt"].ToString() ?? DateTime.UtcNow.ToString()) : DateTime.UtcNow,
                Uri = uri,
                Cid = cid,
                Tid = tid,
                ReplyToPostId = replyToPostId,
                RootPostId = rootPostId,
                FacetsJson = facetsJson,
                IsDeleted = false
            };

            await _unitOfWork.Posts.AddAsync(newPost);
            await _unitOfWork.CompleteAsync();

            // [NEW] Trigger notification for replies to local users
            if (replyToPostId.HasValue)
            {
                var parentPost = await _unitOfWork.Posts.GetByIdAsync(replyToPostId.Value);
                if (parentPost != null)
                {
                    // Check if parent post belongs to a local user
                    var recipient = await _unitOfWork.Users.GetByIdAsync(parentPost.AuthorId);
                    if (recipient != null && !string.IsNullOrEmpty(recipient.Email) && recipient.Email != $"{recipient.Did}@placeholder.com")
                    {
                        var notification = new Notification
                        {
                            Id = Guid.NewGuid(),
                            Tid = ProtocolUtils.GenerateTid(),
                            Type = "reply",
                            SenderId = author.Id,
                            RecipientId = recipient.Id,
                            PostId = parentPost.Id,
                            Content = newPost.Content?.Length > 100 ? newPost.Content.Substring(0, 97) + "..." : newPost.Content,
                            IsRead = false,
                            CreatedAt = DateTime.UtcNow
                        };
                        await _notificationService.CreateNotificationAsync(notification);
                    }
                }
            }

            // Phase 35: Parse Embeds (Media/Links)
            if (record.TryGetValue("embed", out var embedObj) && embedObj is Dictionary<string, object> embed)
            {
                var type = embed.ContainsKey("$type") ? embed["$type"].ToString() : null;

                if (type == "app.bsky.embed.images" && embed.TryGetValue("images", out var imagesList) && imagesList is List<object> images)
                {
                    int pos = 0;
                    foreach (var imgObj in images)
                    {
                        if (imgObj is Dictionary<string, object> img)
                        {
                            var alt = img.ContainsKey("alt") ? img["alt"].ToString() : "";
                            if (img.TryGetValue("image", out var blobObj) && blobObj is Dictionary<string, object> blob)
                            {
                                string blobCid = "";
                                if (blob.TryGetValue("ref", out var refObj)) {
                                    if (refObj is string s) blobCid = s;
                                    else if (refObj is byte[] bytes) blobCid = ProtocolUtils.Base32Encode(bytes);
                                    else if (refObj is Dictionary<string, object> refDict && refDict.TryGetValue("$link", out var link)) blobCid = link.ToString() ?? "";
                                    else blobCid = refObj.ToString() ?? "";
                                }

                                if (!string.IsNullOrEmpty(blobCid))
                                {
                                    await _unitOfWork.PostMedia.AddAsync(new PostMedium
                                    {
                                        Id = Guid.NewGuid(),
                                        PostId = newPost.Id,
                                        Type = "image",
                                        Url = $"https://cdn.bsky.app/img/feed_fullsize/plain/{did}/{blobCid}@jpeg",
                                        AltText = alt,
                                        Position = pos++,
                                        CreatedAt = DateTime.UtcNow
                                    });
                                }
                            }
                        }
                    }
                }
                else if (type == "app.bsky.embed.video" && embed.TryGetValue("video", out var videoBlobObj) && videoBlobObj is Dictionary<string, object> videoBlob)
                {
                    string videoCid = "";
                    if (videoBlob.TryGetValue("ref", out var refObj)) {
                         if (refObj is string s) videoCid = s;
                         else if (refObj is Dictionary<string, object> refDict && refDict.TryGetValue("$link", out var link)) videoCid = link.ToString() ?? "";
                         else videoCid = refObj.ToString() ?? "";
                    }

                    if (!string.IsNullOrEmpty(videoCid))
                    {
                        await _unitOfWork.PostMedia.AddAsync(new PostMedium
                        {
                            Id = Guid.NewGuid(),
                            PostId = newPost.Id,
                            Type = "video",
                            Url = $"https://video.bsky.app/playlist/{did}/{videoCid}/playlist.m3u8",
                            CreatedAt = DateTime.UtcNow
                        });
                    }
                }
                else if (type == "app.bsky.embed.external" && embed.TryGetValue("external", out var externalObj) && externalObj is Dictionary<string, object> external)
                {
                    var lp = new LinkPreview
                    {
                        Id = Guid.NewGuid(),
                        PostId = newPost.Id,
                        Url = external.ContainsKey("uri") ? external["uri"].ToString() ?? "" : "",
                        Title = external.ContainsKey("title") ? external["title"].ToString() : null,
                        Description = external.ContainsKey("description") ? external["description"].ToString() : null,
                        CreatedAt = DateTime.UtcNow
                    };

                    if (external.TryGetValue("thumb", out var thumbObj) && thumbObj is Dictionary<string, object> thumb)
                    {
                        string thumbCid = "";
                        if (thumb.TryGetValue("ref", out var refObj)) {
                            if (refObj is string s) thumbCid = s;
                            else if (refObj is Dictionary<string, object> refDict && refDict.TryGetValue("$link", out var link)) thumbCid = link.ToString() ?? "";
                            else thumbCid = refObj.ToString() ?? "";
                        }

                        if (!string.IsNullOrEmpty(thumbCid))
                        {
                             lp.Image = $"https://cdn.bsky.app/img/feed_fullsize/plain/{did}/{thumbCid}@jpeg";
                        }
                    }

                    await _unitOfWork.LinkPreviews.AddAsync(lp);
                }

                await _unitOfWork.CompleteAsync();
            }

            _logger.LogInformation("Firehose: Ingested remote post {Uri}", uri);

            // Real-time notification via SignalR
            try
            {
                var dto = MapToDto(newPost);
                
                // Get followers to notify them in real-time
                var followerIds = await _unitOfWork.Follows.Query()
                    .Where(f => f.FollowingId == author.Id)
                    .Select(f => f.FollowerId.ToString()) // group names are strings
                    .ToListAsync();

                foreach (var followerId in followerIds)
                {
                    await _postHubContext.Clients.Group($"user-{followerId}").SendAsync("newPost", dto);
                }

                // Also push to a global discovery feed if active
                await _postHubContext.Clients.All.SendAsync("newGlobalPost", dto);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "SignalR notification failed for remote post {Uri}", uri);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing remote firehose post");
        }
    }
    public async Task<List<Guid>> DeletePostAsync(Guid userId, Guid postId)
    {
        var rootPost = await _unitOfWork.Posts.Query()
            .Include(p => p.Author)
            .FirstOrDefaultAsync(p => p.Id == postId);

        if (rootPost == null)
            return new List<Guid>();

        // Ownership check: must be author OR the user's DID must match the author's DID (for remote posts)
        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        bool isOwner = rootPost.AuthorId == userId || (user != null && !string.IsNullOrEmpty(user.Did) && rootPost.Author?.Did == user.Did);

        if (!isOwner)
        {
            _logger.LogWarning("[DeletePostAsync] User {UserId} unauthorized to delete post {PostId} (AuthorId: {AuthorId}, AuthorDid: {AuthorDid})", 
                userId, postId, rootPost.AuthorId, rootPost.Author?.Did);
            return new List<Guid>();
        }

        if (rootPost.IsDeleted == true)
            return new List<Guid> { postId };

        var affectedIds = new List<Guid>();
        var queue = new Queue<Guid>();
        queue.Enqueue(postId);

        while (queue.Count > 0)
        {
            var currentId = queue.Dequeue();
            var post = await _unitOfWork.Posts.Query()
                .Include(p => p.Author)
                .FirstOrDefaultAsync(p => p.Id == currentId);

            if (post == null || post.IsDeleted == true)
                continue;

            affectedIds.Add(currentId);

            // 1. Soft delete the post
            post.IsDeleted = true;
            _unitOfWork.Posts.Update(post);

            // 1b. Background Delete from Repo (Synchronize Federated Content)
            if (post.Author != null && !string.IsNullOrEmpty(post.Author.Did) && !string.IsNullOrEmpty(post.Tid))
            {
                var authorDid = post.Author.Did;
                var postTid = post.Tid;
                _ = Task.Run(async () => {
                    try
                    {
                        using var scope = _scopeFactory.CreateScope();
                        var repoManager = scope.ServiceProvider.GetRequiredService<IRepoManager>();
                        await repoManager.DeleteRecordAsync(authorDid, "app.bsky.feed.post", postTid);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Background task failed to delete repo record for TID {Tid} from DID {Did}", postTid, authorDid);
                    }
                });
            }

            // 2. Decrement Author's PostsCount
            if (post.Author != null)
            {
                post.Author.PostsCount = Math.Max(0, (post.Author.PostsCount ?? 0) - 1);
                _unitOfWork.Users.Update(post.Author);
            }

            // 3. Purge physical relations (Reposts, Bookmarks, Likes)
            var reposts = await _unitOfWork.Reposts.Query().Where(r => r.PostId == currentId).ToListAsync();
            foreach (var r in reposts) _unitOfWork.Reposts.Remove(r);

            var bookmarks = await _unitOfWork.Bookmarks.Query().Where(b => b.PostId == currentId).ToListAsync();
            foreach (var b in bookmarks) _unitOfWork.Bookmarks.Remove(b);

            var likes = await _unitOfWork.Likes.Query().Where(l => l.PostId == currentId).ToListAsync();
            foreach (var l in likes) _unitOfWork.Likes.Remove(l);

            var notifications = await _unitOfWork.Notifications.Query().Where(n => n.PostId == currentId).ToListAsync();
            foreach (var n in notifications) _unitOfWork.Notifications.Remove(n);

            // 4. Cascade to all replies and quotes and descendants
            var relatedIds = await _unitOfWork.Posts.Query()
                .Where(p => (p.IsDeleted == false || p.IsDeleted == null) && 
                           (p.ReplyToPostId == currentId || p.RootPostId == currentId || p.QuotePostId == currentId))
                .Select(p => p.Id)
                .ToListAsync();

            foreach (var rid in relatedIds)
            {
                if (!affectedIds.Contains(rid))
                {
                    queue.Enqueue(rid);
                }
            }
        }

        await _unitOfWork.CompleteAsync();
        // Cleanup caches and search index for all affected posts
        var cleanupTasks = affectedIds.SelectMany(id => {
            var tasks = new List<Task>
            {
                _cacheService.RemoveAsync($"post:{id}"),
                _postHubContext.Clients.All.SendAsync("PostDeleted", id)
            };

            // Wrap search deletion in try-catch
            tasks.Add(Task.Run(async () => {
                try {
                    await _searchService.DeletePostAsync(id);
                } catch (Exception ex) {
                    _logger.LogWarning(ex, "[PostService] Search deletion failed for post {PostId}", id);
                }
            }));

            return tasks;
        }).ToList();

        // Broad timeline/trending invalidation
        cleanupTasks.Add(_cacheService.RemoveAsync($"user:{userId}:timeline"));
        cleanupTasks.Add(_cacheService.RemoveAsync("posts:trending"));

        // THIN-CLIENT: also invalidate author-feed caches to reflect deletion immediately
        // Clear all variants of the cache key (with different cursors and viewerIds)
        if (rootPost.Author != null)
        {
            var author = rootPost.Author;
            var handles = new List<string?> { author.Handle, author.Did }.Where(h => !string.IsNullOrEmpty(h)).ToList();
            var subTypes = new List<string?> { "posts", "replies", "media", "likes", null };
            
            foreach (var h in handles)
            {
                foreach (var t in subTypes)
                {
                    // Clear the base cache key pattern (this will miss cursor/viewerId variants, but Redis doesn't support wildcards in RemoveAsync)
                    // So we use a pattern-based removal approach
                    cleanupTasks.Add(Task.Run(async () => {
                        try
                        {
                            // Clear multiple cursor variants (none, and potential cursor values)
                            var cacheKeys = new List<string>
                            {
                                $"BlueskyAuthorFeed_{h}_{t}_none_{Guid.Empty}",
                                $"BlueskyAuthorFeed_{h}_{t}_none_{userId}",
                                $"BlueskyAuthorFeed_{h}_{t}",
                            };
                            
                            foreach (var key in cacheKeys)
                            {
                                await _distributedCache.RemoveAsync(key);
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "[DeletePostAsync] Failed to clear cache for author feed {Handle}", h);
                        }
                    }));
                }
            }
        }

        await Task.WhenAll(cleanupTasks);

        return affectedIds;
    }

    public async Task<object> ToggleLikeAsync(Guid userId, Guid postId, bool? clientIsLiked = null, string? clientLikeUri = null, string? fallbackUri = null, string? clientCid = null)
    {
        var lockKey = $"lock:like:{userId}:{postId}-{fallbackUri}";
        if (!await _cacheService.TryLockAsync(lockKey, TimeSpan.FromSeconds(4))) 
        {
            return new { isLiked = false, likesCount = 0, error = "Action in progress (resolution or lock contention)" };
        }

        try
        {
            // 1. Fetch User and Token in parallel
            var userTask = _unitOfWork.Users.GetByIdAsync(userId);
            var tokenTask = _userService.GetOrRefreshBlueskyTokenAsync(userId);
            await Task.WhenAll(userTask, tokenTask);

            var user = await userTask;
            var token = await tokenTask;

            if (user == null || string.IsNullOrEmpty(user.Did)) return new { isLiked = false, error = "User not found or missing DID" };

            PostDto? freshPost = null;
            if (postId != Guid.Empty)
            {
                // [OPTIMIZATION] Avoid GetPostByIdAsync(bypassCache: true) as it triggers heavy EnrichAndFilter sequence (7s+ timeout).
                // Instead, use a direct DB lookup. If we need a refresh, we'll do it narrowly.
                var post = await _unitOfWork.Posts.Query()
                    .Include(p => p.Author)
                    .FirstOrDefaultAsync(p => p.Id == postId);

                if (post == null) return new { isLiked = false, error = "Post not found" };
                freshPost = MapToDto(post);

                if (!string.IsNullOrEmpty(clientCid) && clientCid.StartsWith("bafy"))
                {
                    freshPost.Cid = clientCid;
                }
                else if (string.IsNullOrEmpty(freshPost.Cid) || !freshPost.Cid.StartsWith("bafy"))
                {
                    // Check local DB for any other post with this URI that might have a CID
                    var otherCid = await _unitOfWork.Posts.Query()
                        .Where(p => p.Uri == freshPost.Uri && p.Cid != null && p.Cid.StartsWith("bafy"))
                        .Select(p => p.Cid)
                        .FirstOrDefaultAsync();
                    
                    if (!string.IsNullOrEmpty(otherCid))
                    {
                        freshPost.Cid = otherCid;
                    }
                }
            }
            else if (string.IsNullOrEmpty(fallbackUri))
            {
                return new { isLiked = false, error = "Post not found and no fallback URI provided" };
            }
            else
            {
                freshPost = new PostDto { Id = Guid.Empty, Uri = fallbackUri, Cid = clientCid ?? "" };
            }

            // Determine current state
            bool isCurrentlyLiked = clientIsLiked ?? (freshPost.Viewer?.Like != null);
            string? currentLikeUri = clientLikeUri ?? freshPost.Viewer?.Like;

            _logger.LogInformation("[ToggleLikeAsync] User {UserId} toggling Post {PostId}. Uri={Uri}, ClientIsLiked={ClientIsLiked}", 
                userId, postId, freshPost.Uri, clientIsLiked);
            
            bool isLiking = !isCurrentlyLiked;
            bool proxySuccess = false;
            string? newLikeUri = null;
            string? errorMessage = null;

            // 2. AT Protocol Sync
            if (!string.IsNullOrEmpty(token) && !string.IsNullOrEmpty(user.Did) && !string.IsNullOrEmpty(freshPost.Uri))
            {
                if (isLiking)
                {
                    string? targetCid = freshPost.Cid;
                    if (string.IsNullOrEmpty(targetCid) || !targetCid.StartsWith("bafy"))
                    {
                        var cacheKey = $"PostCid_{freshPost.Uri}";
                        try
                        {
                            targetCid = await _distributedCache.GetStringAsync(cacheKey);
                        }
                        catch { }

                        if (string.IsNullOrEmpty(targetCid))
                        {
                            // [FAST PATH] Fetch CID via getPostThread with a 2s timeout and cache result
                            try
                            {
                                using var cidClient = _httpClientFactory.CreateClient();
                                cidClient.DefaultRequestHeaders.Add("User-Agent", "BSkyClone/1.0");
                                using var cidCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                                var cidResp = await cidClient.GetAsync(
                                    $"https://public.api.bsky.app/xrpc/app.bsky.feed.getPostThread?uri={Uri.EscapeDataString(freshPost.Uri!)}&depth=0",
                                    cidCts.Token);
                                if (cidResp.IsSuccessStatusCode)
                                {
                                    var cidJson = await cidResp.Content.ReadAsStringAsync(cidCts.Token);
                                    using var cidDoc = JsonDocument.Parse(cidJson);
                                    if (cidDoc.RootElement.TryGetProperty("thread", out var threadEl) &&
                                        threadEl.TryGetProperty("post", out var postEl) &&
                                        postEl.TryGetProperty("cid", out var cidEl))
                                    {
                                        targetCid = cidEl.GetString() ?? "";
                                        if (!string.IsNullOrEmpty(targetCid))
                                        {
                                            await _distributedCache.SetStringAsync(cacheKey, targetCid, new DistributedCacheEntryOptions
                                            {
                                                AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24)
                                            });
                                        }
                                    }
                                }
                            }
                            catch (Exception cidEx)
                            {
                                _logger.LogWarning("[ToggleLikeAsync] Fast CID fetch failed for {Uri}: {Msg}", freshPost.Uri, cidEx.Message);
                            }
                        }
                        targetCid = string.IsNullOrEmpty(targetCid) ? (freshPost.Cid ?? "") : targetCid;
                    }

                    var likeRecord = new Dictionary<string, object> 
                    {
                        { "$type", "app.bsky.feed.like" },
                        { "subject", new Dictionary<string, object> 
                            { 
                                { "uri", freshPost.Uri! }, 
                                { "cid", targetCid ?? "" } 
                            } 
                        },
                        { "createdAt", DateTime.UtcNow.ToString("O") }
                    };

                    var result = await _xrpcProxy.ProxyRequestAsync(
                        user.Did,
                        "com.atproto.repo.createRecord",
                        new Dictionary<string, string?>(),
                        token,
                        "POST",
                        new { repo = user.Did, collection = "app.bsky.feed.like", record = likeRecord },
                        userId
                    );

                    proxySuccess = result.Success;
                    if (result.Success)
                    {
                        var responseBody = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(result.Content);
                        newLikeUri = responseBody.GetProperty("uri").GetString();
                    }
                    else 
                    {
                        errorMessage = result.Content;
                        _logger.LogWarning("[ToggleLikeAsync] CreateRecord Proxy FAILED: {Error}", errorMessage);
                    }
                }
                else if (!string.IsNullOrEmpty(currentLikeUri))
                {
                    string? likeTid = currentLikeUri.Split('/').Last();
                    var result = await _xrpcProxy.ProxyRequestAsync(
                        user.Did,
                        "com.atproto.repo.deleteRecord",
                        new Dictionary<string, string?>(),
                        token,
                        "POST",
                        new { repo = user.Did, collection = "app.bsky.feed.like", rkey = likeTid },
                        userId
                    );
                    proxySuccess = result.Success;
                    if (!result.Success) 
                    {
                        errorMessage = result.Content;
                        _logger.LogWarning("[ToggleLikeAsync] DeleteRecord Proxy FAILED: {Error}", errorMessage);
                    }
                }
                else
                {
                    // Already unliked or URI missing; assume success to prevent stuck UI
                    proxySuccess = true;
                }
            }

            if (!proxySuccess && !string.IsNullOrEmpty(errorMessage))
            {
                // Treat idempotent AT-Proto conflicts as success:
                // - "Record already exists" means we tried to like but it's already liked → treat as liked OK
                // - "Could not find record" means we tried to unlike but it's already gone → treat as unliked OK
                bool isConflictError = errorMessage.Contains("Could not locate record", StringComparison.OrdinalIgnoreCase)
                    || errorMessage.Contains("Record already exists", StringComparison.OrdinalIgnoreCase)
                    || errorMessage.Contains("not found", StringComparison.OrdinalIgnoreCase);
                
                if (!isConflictError)
                {
                    _logger.LogWarning("[ToggleLikeAsync] Non-recoverable failure: {Error}", errorMessage);
                    return new { isLiked = isCurrentlyLiked, likesCount = freshPost.LikesCount, error = "Interaction failed", detail = errorMessage };
                }
                // Conflict errors: proceed as if it succeeded (the desired state is already on the server)
                _logger.LogInformation("[ToggleLikeAsync] Idempotent conflict on {Action}, treating as success. Error={Error}", isLiking ? "like" : "unlike", errorMessage);
                proxySuccess = true;
                newLikeUri = isLiking ? currentLikeUri : null; // keep existing URI if already liked
            }

            // AT-Proto is the source of truth for likes/reposts.
            // We do NOT persist Like entities locally - AppView ingestion handles eventual consistency.
            // Just compute the optimistic count for the SignalR broadcast.
            int finalLikesCount = isLiking ? (freshPost.LikesCount + 1) : Math.Max(0, freshPost.LikesCount - 1);

            // 3. Local DB Sync (ONLY if valid local post ID is available)
            if (postId != Guid.Empty)
            {
                if (isLiking)
                {
                    // Create Local DB Record
                    var existingLike = await _unitOfWork.Likes.Query().FirstOrDefaultAsync(l => l.PostId == postId && l.UserId == userId);
                    if (existingLike == null && (string.IsNullOrEmpty(token) || proxySuccess))
                    {
                        var like = new Like { Tid = GenerateTid(), PostId = postId, UserId = userId, CreatedAt = DateTime.UtcNow, Uri = newLikeUri };
                        await _unitOfWork.Likes.AddAsync(like);
                        
                        var postToUpdate = await _unitOfWork.Posts.GetByIdAsync(postId);
                        if (postToUpdate != null) {
                            postToUpdate.LikesCount = (postToUpdate.LikesCount ?? 0) + 1;
                            _unitOfWork.Posts.Update(postToUpdate);
                            finalLikesCount = postToUpdate.LikesCount ?? 0;
                        }
                    }
                }
                else
                {
                    var existingLike = await _unitOfWork.Likes.Query().FirstOrDefaultAsync(l => l.PostId == postId && l.UserId == userId);
                    if (existingLike != null && (string.IsNullOrEmpty(token) || proxySuccess))
                    {
                        _unitOfWork.Likes.Remove(existingLike);

                        var postToUpdate = await _unitOfWork.Posts.GetByIdAsync(postId);
                        if (postToUpdate != null && (postToUpdate.LikesCount ?? 0) > 0) {
                            postToUpdate.LikesCount = (postToUpdate.LikesCount ?? 0) - 1;
                            _unitOfWork.Posts.Update(postToUpdate);
                            finalLikesCount = postToUpdate.LikesCount ?? 0;
                        }
                    }
                }

                await _unitOfWork.CompleteAsync();
            }

            // Broadcast stats update
            var timestamp = DateTime.UtcNow;
            await _postHubContext.Clients.All.SendAsync("UpdatePostStats", new 
            { 
                postId, 
                uri = freshPost.Uri,
                tid = freshPost.Tid,
                likesCount = finalLikesCount,
                repostsCount = freshPost.RepostsCount,
                bookmarksCount = freshPost.BookmarksCount,
                timestamp
            });

            return new 
            { 
                isLiked = isLiking, 
                likeUri = newLikeUri
            };
        }
        finally
        {
            await _cacheService.ReleaseLockAsync(lockKey);
        }
    }

    public async Task<object> ToggleBookmarkAsync(Guid userId, Guid postId, string? uri = null)
    {
        var resolvedUri = uri ?? (postId == Guid.Empty ? null : await _unitOfWork.Posts.Query().AsNoTracking().Where(p => p.Id == postId).Select(p => p.Uri).FirstOrDefaultAsync());
        var lockSubject = !string.IsNullOrEmpty(resolvedUri) ? resolvedUri : postId.ToString();
        var userLockKey = $"lock:bookmark:{userId}:{lockSubject}";

        if (!await _cacheService.TryLockAsync(userLockKey, TimeSpan.FromSeconds(5)))
        {
            return new { isBookmarked = false, bookmarksCount = 0, error = "Action in progress (user lock)" };
        }

        try
        {
            // 1. Resolve Post once (prefer Tid index seek when URI has a <=20 char rkey)
            Post? post = null;
            if (postId != Guid.Empty)
            {
                post = await _unitOfWork.Posts.Query().FirstOrDefaultAsync(p => p.Id == postId);
            }

            if (post == null && !string.IsNullOrEmpty(resolvedUri))
            {
                var uriRkey = resolvedUri.Split('/').LastOrDefault();
                if (!string.IsNullOrEmpty(uriRkey) && uriRkey.Length <= 20)
                {
                    post = await _unitOfWork.Posts.Query().FirstOrDefaultAsync(p => p.Tid == uriRkey);
                }
                if (post == null)
                {
                    post = await _unitOfWork.Posts.Query().FirstOrDefaultAsync(p => p.Uri == resolvedUri);
                }

                if (post == null)
                {
                    _logger.LogInformation("[ToggleBookmarkAsync] Creating standalone stub for {Uri}", resolvedUri);

                    Guid authorId = Guid.Empty;
                    try
                    {
                        var parts = resolvedUri.Split('/');
                        var did = parts.Length > 2 ? parts[2] : null;
                        if (!string.IsNullOrEmpty(did))
                        {
                            var author = await _unitOfWork.Users.Query()
                                .AsNoTracking()
                                .FirstOrDefaultAsync(u => u.Did == did);

                            if (author == null)
                            {
                                author = new User
                                {
                                    Id = Guid.NewGuid(),
                                    Did = did,
                                    Handle = did.Replace(":", "-").Replace(".", "-"),
                                    CreatedAt = DateTime.UtcNow,
                                    IsDeleted = false
                                };
                                await _unitOfWork.Users.AddAsync(author);
                                await _unitOfWork.CompleteAsync();
                            }
                            authorId = author.Id;
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning("[ToggleBookmarkAsync] Failed to resolve author for stub {Uri}: {Msg}", resolvedUri, ex.Message);
                    }

                    if (authorId == Guid.Empty) authorId = userId;

                    post = new Post
                    {
                        Id = Guid.NewGuid(),
                        Uri = resolvedUri,
                        Tid = resolvedUri.Split('/').Last(),
                        AuthorId = authorId,
                        CreatedAt = DateTime.UtcNow,
                        Content = "[Remote interaction...]",
                        IsDeleted = false
                    };
                    await _unitOfWork.Posts.AddAsync(post);

                    try
                    {
                        await _unitOfWork.CompleteAsync();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning("[ToggleBookmarkAsync] Post stub creation race for {Uri}: {Msg}", resolvedUri, ex.Message);
                        post = (!string.IsNullOrEmpty(uriRkey) && uriRkey.Length <= 20
                            ? await _unitOfWork.Posts.Query().FirstOrDefaultAsync(p => p.Tid == uriRkey)
                            : null) ?? await _unitOfWork.Posts.Query().FirstOrDefaultAsync(p => p.Uri == resolvedUri);
                        if (post == null) throw;
                    }
                }
                postId = post.Id;

                // Hydrate stub in background only when stub was just created/has placeholder content
                if (post.Content == "[Remote interaction...]")
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            using var scope = _scopeFactory.CreateScope();
                            var bgPostService = scope.ServiceProvider.GetRequiredService<IPostService>();
                            await bgPostService.GetPostByUriAsync(resolvedUri, userId, bypassCache: true);
                        }
                        catch { }
                    });
                }
            }

            if (post == null) return new { isBookmarked = false, bookmarksCount = 0, error = "Post target not found" };

            // 2. Toggle Bookmark
            var existing = await _unitOfWork.Bookmarks.Query().FirstOrDefaultAsync(b => b.PostId == postId && b.UserId == userId);
            bool isBookmarked;

            if (existing != null)
            {
                _unitOfWork.Bookmarks.Remove(existing);
                isBookmarked = false;
                post.BookmarksCount = Math.Max(0, post.BookmarksCount - 1);
            }
            else
            {
                await _unitOfWork.Bookmarks.AddAsync(new Bookmark
                {
                    PostId = postId,
                    UserId = userId,
                    Tid = ProtocolUtils.GenerateTid(),
                    CreatedAt = DateTime.UtcNow
                });
                isBookmarked = true;
                post.BookmarksCount = post.BookmarksCount + 1;
            }

            await _unitOfWork.CompleteAsync();

            var cacheInvalidatePostTask = _cacheService.RemoveAsync($"post:{postId}");
            var cacheInvalidateBookmarksTask = _distributedCache.SetStringAsync(
                $"bookmarks:ver:{userId}",
                Guid.NewGuid().ToString("N"),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1) });
            await Task.WhenAll(cacheInvalidatePostTask, cacheInvalidateBookmarksTask);

            // Broadcast Updates
            var timestamp = DateTime.UtcNow;
            await _postHubContext.Clients.All.SendAsync("UpdatePostStats", new
            {
                postId,
                uri = post.Uri,
                tid = post.Tid,
                likesCount = post.LikesCount ?? 0,
                repostsCount = post.RepostsCount ?? 0,
                bookmarksCount = post.BookmarksCount,
                timestamp
            });

            return new { isBookmarked, bookmarksCount = post.BookmarksCount };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[ToggleBookmarkAsync] Error saving bookmark for user {UserId}, Post {PostId}, URI {Uri}", userId, postId, resolvedUri);
            throw;
        }
        finally
        {
            await _cacheService.ReleaseLockAsync(userLockKey);
        }
    }

    public async Task<object> ToggleRepostAsync(Guid userId, Guid postId, bool? clientIsReposted = null, string? clientRepostUri = null, string? fallbackUri = null)
    {
        var lockKey = $"lock:repost:{userId}:{postId}-{fallbackUri}";
        if (!await _cacheService.TryLockAsync(lockKey, TimeSpan.FromSeconds(10))) // Increase to 10s to allow for remote ingestion
        {
            return new { isReposted = false, repostsCount = 0, error = "Action in progress (resolution or lock contention)" };
        }

        try
        {
            // 1. Fetch User and Token in parallel
            var userTask = _unitOfWork.Users.GetByIdAsync(userId);
            var tokenTask = _userService.GetOrRefreshBlueskyTokenAsync(userId);
            await Task.WhenAll(userTask, tokenTask);

            var user = await userTask;
            var token = await tokenTask;

            if (user == null || string.IsNullOrEmpty(user.Did)) return new { isReposted = false, error = "User not found or missing DID" };

            PostDto? freshPost = null;
            if (postId != Guid.Empty)
            {
                // [OPTIMIZATION] Avoid GetPostByIdAsync(bypassCache: true) as it triggers heavy EnrichAndFilter sequence (7s+ timeout).
                var post = await _unitOfWork.Posts.Query()
                    .Include(p => p.Author)
                    .FirstOrDefaultAsync(p => p.Id == postId);

                if (post == null) 
                {
                    _logger.LogWarning("[ToggleRepostAsync] Post {PostId} NOT FOUND in DB.", postId);
                    return new { isReposted = false, error = "Post not found" };
                }
                freshPost = MapToDto(post);

                // Ensure we have a valid CID
                if (string.IsNullOrEmpty(freshPost.Cid) || !freshPost.Cid.StartsWith("bafy"))
                {
                    var otherCid = await _unitOfWork.Posts.Query()
                        .Where(p => p.Uri == freshPost.Uri && p.Cid != null && p.Cid.StartsWith("bafy"))
                        .Select(p => p.Cid)
                        .FirstOrDefaultAsync();
                    
                    if (!string.IsNullOrEmpty(otherCid))
                    {
                        freshPost.Cid = otherCid;
                    }
                }
            }
            else if (string.IsNullOrEmpty(fallbackUri))
            {
                return new { isReposted = false, error = "Post not found and no fallback URI provided" };
            }
            else
            {
                freshPost = new PostDto { Id = Guid.Empty, Uri = fallbackUri, Cid = "" };
            }

            // Determine current state
            bool isCurrentlyReposted = clientIsReposted ?? (freshPost.Viewer?.Repost != null);
            string? currentRepostUri = clientRepostUri ?? freshPost.Viewer?.Repost;
            bool isReposting = !isCurrentlyReposted;
            
            _logger.LogInformation("[ToggleRepostAsync] User {UserId} toggling Post {PostId}. Uri={Uri}, ClientIsReposted={ClientIsReposted}", 
                userId, postId, freshPost.Uri, clientIsReposted);

            bool proxySuccess = false;
            string? newRepostUri = null;
            string? errorMessage = null;

            // 2. AT Protocol Sync
            if (!string.IsNullOrEmpty(token))
            {
                if (isReposting)
                {
                    string? targetCid = freshPost.Cid;
                    if (string.IsNullOrEmpty(targetCid) || !targetCid.StartsWith("bafy"))
                    {
                        // [FAST PATH] Fetch only the CID via getPostThread?depth=0 - much faster than full ingestion
                        try
                        {
                            using var cidClient = _httpClientFactory.CreateClient();
                            cidClient.DefaultRequestHeaders.Add("User-Agent", "BSkyClone/1.0");
                            using var cidCts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                            var cidResp = await cidClient.GetAsync(
                                $"https://public.api.bsky.app/xrpc/app.bsky.feed.getPostThread?uri={Uri.EscapeDataString(freshPost.Uri!)}&depth=0",
                                cidCts.Token);
                            if (cidResp.IsSuccessStatusCode)
                            {
                                var cidJson = await cidResp.Content.ReadAsStringAsync(cidCts.Token);
                                using var cidDoc = System.Text.Json.JsonDocument.Parse(cidJson);
                                if (cidDoc.RootElement.TryGetProperty("thread", out var threadEl) &&
                                    threadEl.TryGetProperty("post", out var postEl) &&
                                    postEl.TryGetProperty("cid", out var cidEl))
                                {
                                    targetCid = cidEl.GetString() ?? "";
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "[ToggleRepostAsync] CID-only fast path failed for remote URI {Uri}", freshPost.Uri);
                        }

                        // Last resort fallback if fast-path failed
                        if (string.IsNullOrEmpty(targetCid) || !targetCid.StartsWith("bafy"))
                        {
                            var viewerState = (await GetViewerStateFromAppViewAsync(userId, new[] { freshPost.Uri! })).FirstOrDefault();
                            targetCid = viewerState?.Cid ?? freshPost.Cid ?? "";
                        }
                    }

                    var repostRecord = new Dictionary<string, object>
                    {
                        { "$type", "app.bsky.feed.repost" },
                        { "subject", new Dictionary<string, object> 
                            { 
                                { "uri", freshPost.Uri! }, 
                                { "cid", targetCid ?? "" } 
                            } 
                        },
                        { "createdAt", DateTime.UtcNow.ToString("O") }
                    };

                    var result = await _xrpcProxy.ProxyRequestAsync(
                        user.Did,
                        "com.atproto.repo.createRecord",
                        new Dictionary<string, string?>(),
                        token,
                        "POST",
                        new { repo = user.Did, collection = "app.bsky.feed.repost", record = repostRecord },
                        userId
                    );

                    proxySuccess = result.Success;
                    if (result.Success)
                    {
                        var responseBody = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(result.Content);
                        newRepostUri = responseBody.GetProperty("uri").GetString();
                    }
                    else
                    {
                        errorMessage = result.Content;
                        _logger.LogWarning("[ToggleRepostAsync] CreateRecord Proxy FAILED: {Error}", errorMessage);
                    }
                }
                else if (!string.IsNullOrEmpty(currentRepostUri))
                {
                    string? repostTid = currentRepostUri.Split('/').Last();
                    var result = await _xrpcProxy.ProxyRequestAsync(
                        user.Did,
                        "com.atproto.repo.deleteRecord",
                        new Dictionary<string, string?>(),
                        token,
                        "POST",
                        new { repo = user.Did, collection = "app.bsky.feed.repost", rkey = repostTid },
                        userId
                    );
                    proxySuccess = result.Success;
                    if (!result.Success) 
                    {
                        errorMessage = result.Content;
                        _logger.LogWarning("[ToggleRepostAsync] DeleteRecord Proxy FAILED: {Error}", errorMessage);
                    }
                }
                else
                {
                    // Already unreposted
                    proxySuccess = true;
                }
            }

            if (!proxySuccess && !string.IsNullOrEmpty(errorMessage))
            {
                bool isConflictError = errorMessage.Contains("Could not locate record", StringComparison.OrdinalIgnoreCase)
                    || errorMessage.Contains("Record already exists", StringComparison.OrdinalIgnoreCase)
                    || errorMessage.Contains("not found", StringComparison.OrdinalIgnoreCase);
                
                if (!isConflictError)
                {
                    _logger.LogWarning("[ToggleRepostAsync] Non-recoverable failure: {Error}", errorMessage);
                    return new { isReposted = isCurrentlyReposted, repostsCount = freshPost.RepostsCount, error = "Interaction failed", detail = errorMessage };
                }
                _logger.LogInformation("[ToggleRepostAsync] Idempotent conflict on {Action}, treating as success.", isReposting ? "repost" : "unrepost");
                proxySuccess = true;
                newRepostUri = isReposting ? currentRepostUri : null;
            }

            // AT-Proto is the source of truth for reposts.
            // We do NOT persist Repost entities locally - AppView ingestion handles eventual consistency.
            int finalRepostsCount = isReposting ? freshPost.RepostsCount + 1 : Math.Max(0, freshPost.RepostsCount - 1);

            // Broadcast
            var timestamp = DateTime.UtcNow;
            await _postHubContext.Clients.All.SendAsync("UpdatePostStats", new 
            { 
                postId, 
                uri = freshPost.Uri,
                tid = freshPost.Tid,
                likesCount = freshPost.LikesCount,
                repostsCount = finalRepostsCount,
                bookmarksCount = freshPost.BookmarksCount,
                timestamp
            });

            return new 
            { 
                isReposted = isReposting, 
                repostUri = newRepostUri
            };
        }
        finally
        {
            await _cacheService.ReleaseLockAsync(lockKey);
        }
    }


    public async Task<IEnumerable<PostDto>> GetPostRepliesAsync(Guid postId, Guid? viewerId = null, int skip = 0, int take = 20)
    {
        _logger.LogInformation("[PostService] GetPostRepliesAsync: Fetching replies for PostId {PostId}, skip={Skip}, take={Take}", postId, skip, take);

        var replies = await _unitOfWork.Posts.Query()
            .Include(p => p.Author)
            .Include(p => p.PostMedia)
            .Include(p => p.LinkPreview)
            .Include(p => p.QuotePost).ThenInclude(qp => qp!.Author)
            .Include(p => p.QuotePost).ThenInclude(qp => qp!.PostMedia)
            .Include(p => p.QuotePost).ThenInclude(qp => qp!.LinkPreview)
            .Include(p => p.ReplyToPost)
            .Include(p => p.RootPost)
            .AsSplitQuery()
            .Where(p => p.ReplyToPostId == postId && (p.IsDeleted == false || p.IsDeleted == null))
            .OrderBy(p => p.CreatedAt)
            .ThenBy(p => p.Id) // Ensure stable sorting
            .Skip(skip)
            .Take(take)
            .ToListAsync();

        // [ON-DEMAND INGESTION] If we have fewer than requested and the post claims to have more, fetch from remote
        if (replies.Count < take)
        {
            var parentPost = await _unitOfWork.Posts.GetByIdAsync(postId);
            if (parentPost != null && !string.IsNullOrEmpty(parentPost.Uri) && parentPost.Uri.StartsWith("at://"))
            {
                 // Check if the total ingested direct replies is actually less than the remote count
                 var totalLocalCount = await _unitOfWork.Posts.Query()
                     .CountAsync(p => p.ReplyToPostId == postId && (p.IsDeleted == false || p.IsDeleted == null));
                 
                 if (totalLocalCount < (parentPost.RepliesCount ?? 0))
                 {
                     _logger.LogInformation("[PostService] Local replies ({Local}) < Remote ({Remote}). Triggering Sync Ingestion for {Uri}", 
                         totalLocalCount, parentPost.RepliesCount, parentPost.Uri);
                         
                     // Sync fetch thread to populate DB securely without heavy HTTP mapping overhead
                     await SyncRemoteThreadToDbAsync(parentPost.Uri);
                     
                     // Re-query (synchronously now that ingestion happened)
                     replies = await _unitOfWork.Posts.Query()
                        .Include(p => p.Author)
                        .Include(p => p.PostMedia)
                        .Include(p => p.LinkPreview)
                        .Include(p => p.QuotePost).ThenInclude(qp => qp!.Author)
                        .Include(p => p.QuotePost).ThenInclude(qp => qp!.PostMedia)
                        .Include(p => p.QuotePost).ThenInclude(qp => qp!.LinkPreview)
                        .Include(p => p.ReplyToPost)
                        .Include(p => p.RootPost)
                        .AsSplitQuery()
                        .Where(p => p.ReplyToPostId == postId && (p.IsDeleted == false || p.IsDeleted == null))
                        .OrderBy(p => p.CreatedAt)
                        .ThenBy(p => p.Id) // Stable sort
                        .Skip(skip)
                        .Take(take)
                        .ToListAsync();
                
                _logger.LogInformation("[PostService] GetPostRepliesAsync: Re-query returned {Count} replies.", replies.Count);
            }
        }
    }

        _logger.LogInformation("[PostService] GetPostRepliesAsync: Found {Count} replies in database for PostId {PostId}", replies.Count, postId);

        var replyDtos = replies.Select(MapToDto).ToList();

        replyDtos = await EnrichAndFilterPostsAsync(replyDtos, viewerId ?? Guid.Empty, forceDropHidden: false);

        return replyDtos;
    }

    public async Task SyncRemoteThreadToDbAsync(string uri)
    {
        if (string.IsNullOrEmpty(uri) || !uri.StartsWith("at://")) return;
        try
        {
            using var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(30); // Prevent 504 Gateway hangs
            client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone/1.0");

            var response = await client.GetAsync(
                $"https://api.bsky.app/xrpc/app.bsky.feed.getPostThread?uri={Uri.EscapeDataString(uri)}&depth=6&parentHeight=80");

            if (!response.IsSuccessStatusCode)
            {
                response = await client.GetAsync(
                    $"https://public.api.bsky.app/xrpc/app.bsky.feed.getPostThread?uri={Uri.EscapeDataString(uri)}&depth=6&parentHeight=80");
            }

            if (response.IsSuccessStatusCode)
            {
                var rawJson = await response.Content.ReadAsStringAsync();
                var jObject = Newtonsoft.Json.Linq.JObject.Parse(rawJson);
                var threadNode = jObject["thread"];
                if (threadNode != null)
                {
                    // Await full ingestion natively! This ensures subsequent DB queries yield accurate results.
                    await IngestThreadRecursiveAsync(threadNode);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[SyncRemoteThreadToDbAsync] Failed to sync remote thread natively for URI {Uri}", uri);
        }
    }

    public async Task<IEnumerable<PostDto>> GetTrendingPostsAsync(Guid? viewerId = null, int skip = 0, int take = 30, List<string>? userInterests = null, bool bypassCache = false, bool skipDeepResolution = false, CancellationToken ct = default)
    {
        var cacheKey = $"posts:trending:v3";
        var now = DateTime.UtcNow;

        // 1. Get the "Global Trending Pool" (1000 posts)
        List<PostDto>? globalPool = null;
        if (!bypassCache)
        {
            globalPool = await _cacheService.GetAsync<List<PostDto>>(cacheKey);
        }

        if (globalPool == null)
        {
            try
            {
                var threeDaysAgo = now.AddDays(-3);
                
                // STAGE 1: Lightweight Candidate Fetch (No heavy includes)
                // We only fetch enough info to rank the posts.
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var topCandidateData = await _unitOfWork.Posts.Query()
                    .Where(p => (p.IsDeleted == false || p.IsDeleted == null) && p.ReplyToPostId == null && p.CreatedAt >= threeDaysAgo && !string.IsNullOrEmpty(p.Content))
                    .Select(p => new {
                        p.Id,
                        p.CreatedAt,
                        p.LikesCount,
                        p.RepostsCount,
                        p.RepliesCount
                    })
                    .OrderByDescending(p => p.LikesCount) // SARGable: allows index usage unlike (p.LikesCount ?? 0)
                    .Take(1500)
                    .ToListAsync(cts.Token);

                if (!topCandidateData.Any()) return new List<PostDto>();

                // Initial Global Scoring in memory
                var scoredIds = topCandidateData
                    .Select(p => {
                        var ageInHours = (now - (p.CreatedAt ?? now)).TotalHours;
                        var rawScore = (double)((p.LikesCount ?? 0) * 2 + (p.RepostsCount ?? 0) * 3 + (p.RepliesCount ?? 0));
                        var decayScore = rawScore / Math.Pow(ageInHours + 2, 1.5);
                        return new { p.Id, BaseScore = decayScore };
                    })
                    .OrderByDescending(x => x.BaseScore)
                    .Take(300) 
                    .Select(x => x.Id)
                    .ToList();

                // STAGE 2: Targeted Batch Hydration
                // Now we fetch all info (8 includes) for ONLY the top 300 posts.
                var topPosts = await _unitOfWork.Posts.Query()
                    .Include(p => p.Author)
                    .Include(p => p.PostMedia)
                    .Include(p => p.LinkPreview)
                    .Include(p => p.QuotePost).ThenInclude(qp => qp!.Author)
                    .Include(p => p.QuotePost).ThenInclude(qp => qp!.PostMedia)
                    .Include(p => p.QuotePost).ThenInclude(qp => qp!.LinkPreview)
                    .Include(p => p.Interests)
                    .Include(p => p.Hashtags)
                    .Where(p => scoredIds.Contains(p.Id))
                    .ToListAsync();

                globalPool = topPosts.Select(p => MapToDto(p)).ToList();
                
                // Cache for 15 minutes (was 5)
                await _cacheService.SetAsync(cacheKey, globalPool, TimeSpan.FromMinutes(15));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[PostService] GetTrendingPostsAsync Global Fetch Error");
                // Fallback: try to return stale cache if available
                var stale = await _cacheService.GetAsync<List<PostDto>>(cacheKey);
                if (stale != null) return stale;
                return new List<PostDto>();
            }
        }

        // 2. Apply Personalization if Interests are provided
        IEnumerable<PostDto> resultPool = globalPool;
        if (userInterests != null && userInterests.Any())
        {
            var normalizedInterests = userInterests.Select(i => i.ToLower()).ToList();
            resultPool = globalPool
                .Select((p, index) => {
                    double boost = 1.0;
                    var tags = p.Tags.Select(t => t.ToLower()).ToList();
                    var interests = p.Interests.Select(i => i.ToLower()).ToList();
                    
                    foreach (var ui in normalizedInterests)
                    {
                        if (tags.Contains(ui) || interests.Contains(ui)) boost += 0.5;
                        else if (p.Content != null && p.Content.ToLower().Contains(ui)) boost += 0.2;
                    }

                    // Score = Inverse original rank * boost
                    // This way a moderately trending post that matches interests can jump to the top
                    double personalizedScore = (500 - index) * boost;
                    return new { Post = p, Score = personalizedScore };
                })
                .OrderByDescending(x => x.Score)
                .Select(x => x.Post);
        }

        var resultDtos = resultPool.Skip(skip).Take(take).ToList();

        if (resultDtos.Any())
        {
            var token = viewerId.HasValue && viewerId != Guid.Empty ? await _userService.GetOrRefreshBlueskyTokenAsync(viewerId.Value) : null;
            var enriched = await EnrichAndFilterPostsAsync(resultDtos, viewerId ?? Guid.Empty, token, false, true, !string.IsNullOrEmpty(token), skipDeepResolution: skipDeepResolution);
            return enriched.ToList();
        }

        return resultDtos;
    }
    public async Task<IEnumerable<PostDto>> GetTrendingPosts24hAsync(Guid? viewerId = null, int limit = 50, int skip = 0, bool bypassCache = false, bool skipDeepResolution = false, CancellationToken ct = default)
    {
        try
        {
            var cacheKey = $"posts:trending:24h:{limit}:{skip}";
            if (!bypassCache)
            {
                var cached = await _cacheService.GetAsync<IEnumerable<PostDto>>(cacheKey);
                if (cached != null) return cached;
            }

            var posts = await _unitOfWork.Posts.GetTrendingPosts24hAsync(limit, skip);
            var token = viewerId.HasValue && viewerId != Guid.Empty ? await _userService.GetOrRefreshBlueskyTokenAsync(viewerId.Value) : null;
            var postDtos = posts.Select(MapToDto).ToList();

            postDtos = await EnrichAndFilterPostsAsync(postDtos, viewerId ?? Guid.Empty, token, false, true, !string.IsNullOrEmpty(token), skipDeepResolution: skipDeepResolution);

            if (postDtos.Any())
            {
                await _cacheService.SetAsync(cacheKey, postDtos, TimeSpan.FromMinutes(5));
            }

            return postDtos;
        }
        catch (Exception ex)
        {
            System.Console.WriteLine($"[PostService] GetTrendingPosts24hAsync: Error: {ex.Message}");
            return new List<PostDto>();
        }
    }

    /// <summary>
    /// Fetches media-rich posts from prominent public Bluesky accounts for unauthenticated (guest) users.
    /// Uses app.bsky.feed.getAuthorFeed which works on the public API without authentication.
    /// </summary>
    public async Task<IEnumerable<PostDto>> GetGuestDiscoverPostsAsync(int take = 20, int skip = 0)
    {
        try
        {
            // Prominent public Bluesky accounts known to post frequently with media
            var publicActors = new[]
            {
                "bsky.app",
                "nytimes.com",
                "rebekahbsky.bsky.social",
                "natgeowild.bsky.social",
                "nasa.gov"
            };

            using var httpClient = _httpClientFactory.CreateClient();
            httpClient.DefaultRequestHeaders.Add("User-Agent", "BSkyClone/1.0");

            var allPosts = new List<PostDto>();
            var perActor = Math.Max(8, (int)Math.Ceiling((take + skip + 5) / (double)publicActors.Length));

            foreach (var actor in publicActors)
            {
                try
                {
                    var url = $"https://public.api.bsky.app/xrpc/app.bsky.feed.getAuthorFeed?actor={Uri.EscapeDataString(actor)}&limit={perActor}&filter=posts_and_author_threads";
                    var response = await httpClient.GetAsync(url);
                    if (!response.IsSuccessStatusCode) continue;

                    var content = await response.Content.ReadAsStringAsync();
                    using var doc = System.Text.Json.JsonDocument.Parse(content);
                    if (!doc.RootElement.TryGetProperty("feed", out var feedArray)) continue;


                    var posts = MapBlueskyFeed(feedArray);
                    allPosts.AddRange(posts);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "[GetGuestDiscoverPostsAsync] Error fetching actor feed for {Actor}", actor);
                }
            }

            // Shuffle to mix up accounts, then paginate
            var rng = new Random();
            var shuffled = allPosts.OrderBy(_ => rng.Next()).Skip(skip).Take(take).ToList();

            var limitedPosts = shuffled;

            return await EnrichAndFilterPostsAsync(limitedPosts, Guid.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[PostService] GetGuestDiscoverPostsAsync: Error");
            // Fall back to local trending if remote fails
            return await GetTrendingPosts24hAsync(null, take, skip);
        }
    }

    public async Task<PagedPostDto> GetBookmarkedPostsAsync(Guid userId, int skip = 0, int take = 20)
    {
        _logger.LogInformation("[PostService] GetBookmarkedPostsAsync: Fetching bookmarks for UserId: {UserId}, skip={Skip}, take={Take}", userId, skip, take);

        // 1. Versioned Distributed Cache Check (60s TTL; 500ms Redis timeout so cache hiccups never stall)
        string cacheVersion = "0";
        try
        {
            using var verCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            cacheVersion = await _distributedCache.GetStringAsync($"bookmarks:ver:{userId}", verCts.Token) ?? "0";
        }
        catch { }

        var cacheKey = $"bookmarks:v4:{userId}:v{cacheVersion}:{skip}:{take}";
        try
        {
            using var cacheCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            var cachedJson = await _distributedCache.GetStringAsync(cacheKey, cacheCts.Token);
            if (!string.IsNullOrEmpty(cachedJson))
            {
                var cachedDto = System.Text.Json.JsonSerializer.Deserialize<PagedPostDto>(cachedJson);
                if (cachedDto?.Posts != null)
                {
                    _logger.LogInformation("[PostService] GetBookmarkedPostsAsync: Cache hit with {Count} posts for user {UserId}", cachedDto.Posts.Count(), userId);
                    return cachedDto;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[GetBookmarkedPostsAsync] Cache read error for key {CacheKey}", cacheKey);
        }

        // 2. Fetch paged bookmark PostIds using IX_Bookmarks_UserId_CreatedAt (skip+take+1 avoids a second COUNT query when on last page)
        var pageRefs = await _unitOfWork.Bookmarks.Query()
            .AsNoTracking()
            .Where(b => b.UserId == userId)
            .OrderByDescending(b => b.CreatedAt)
            .Skip(skip)
            .Take(take + 1)
            .Select(b => new { b.PostId })
            .ToListAsync();

        var hasMore = pageRefs.Count > take;
        var pagePostIds = pageRefs.Take(take).Select(x => x.PostId).ToList();
        if (pagePostIds.Count == 0)
        {
            return new PagedPostDto { Posts = new List<PostDto>(), Cursor = null };
        }

        // Fetch full Posts directly by PK so EF Core keeps every Include (Select(b => b.Post) would drop Includes!)
        var loadedPosts = await _unitOfWork.Posts.Query()
            .Where(p => pagePostIds.Contains(p.Id))
            .Include(p => p.Author)
            .Include(p => p.PostMedia)
            .Include(p => p.LinkPreview)
            .Include(p => p.QuotePost).ThenInclude(qp => qp!.Author)
            .Include(p => p.QuotePost).ThenInclude(qp => qp!.PostMedia)
            .Include(p => p.QuotePost).ThenInclude(qp => qp!.LinkPreview)
            .Include(p => p.ReplyToPost).ThenInclude(rp => rp!.Author)
            .AsNoTracking()
            .AsSplitQuery()
            .ToListAsync();

        var postsById = loadedPosts.ToDictionary(p => p.Id);
        var orderedPosts = pagePostIds
            .Where(id => postsById.ContainsKey(id))
            .Select(id => postsById[id])
            .ToList();

        var postDtos = orderedPosts.Select(MapToDto).ToList();

        // 3. On-demand Remote Hydration: read cached token only (NEVER block 8-16s on token refresh)
        string? token = null;
        try
        {
            using var tokCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
            token = userId != Guid.Empty ? await _distributedCache.GetStringAsync($"BlueskyToken_{userId}", tokCts.Token) : null;
        }
        catch { }

        var stubDtos = postDtos
            .Where(p => !string.IsNullOrEmpty(p.Uri) && p.Uri.StartsWith("at://") && (
                p.Content == "[Remote interaction...]" ||
                (string.IsNullOrWhiteSpace(p.Content) && (p.Media == null || p.Media.Count == 0) && p.QuotePost == null) ||
                p.Author == null ||
                p.Author.Handle == "unknown" ||
                string.IsNullOrEmpty(p.Author.Handle) ||
                p.Author.Handle == p.Author.Did))
            .ToList();

        if (stubDtos.Any())
        {
            _logger.LogInformation("[GetBookmarkedPostsAsync] Hydrating {Count} stub remote posts from Bluesky AppView", stubDtos.Count);
            try
            {
                var stubUris = stubDtos.Select(s => s.Uri!).Distinct().ToList();
                using var hydrateClient = _httpClientFactory.CreateClient();
                hydrateClient.Timeout = TimeSpan.FromSeconds(3);
                hydrateClient.DefaultRequestHeaders.Add("User-Agent", "BSkyClone-Backend");
                if (!string.IsNullOrEmpty(token))
                    hydrateClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

                var queryStr = string.Join("&", stubUris.Select(u => $"uris={Uri.EscapeDataString(u)}"));
                var baseUrl = !string.IsNullOrEmpty(token) ? "https://api.bsky.app" : "https://public.api.bsky.app";
                var res = await hydrateClient.GetAsync($"{baseUrl}/xrpc/app.bsky.feed.getPosts?{queryStr}");
                if (!res.IsSuccessStatusCode && !string.IsNullOrEmpty(token))
                {
                    res = await hydrateClient.GetAsync($"https://public.api.bsky.app/xrpc/app.bsky.feed.getPosts?{queryStr}");
                }

                if (res.IsSuccessStatusCode)
                {
                    var jsonContent = await res.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(jsonContent);
                    if (doc.RootElement.TryGetProperty("posts", out var remotePostsArr) && remotePostsArr.ValueKind == JsonValueKind.Array)
                    {
                        var fetchedDtos = remotePostsArr.EnumerateArray()
                            .Select(el => MapBlueskyPost(el))
                            .Where(d => d != null && !string.IsNullOrEmpty(d.Uri))
                            .Select(d => d!)
                            .ToList();
                        var fetchedDict = fetchedDtos.Where(f => !string.IsNullOrEmpty(f.Uri)).ToDictionary(f => f.Uri!, StringComparer.OrdinalIgnoreCase);

                        for (int i = 0; i < postDtos.Count; i++)
                        {
                            if (!string.IsNullOrEmpty(postDtos[i].Uri) && fetchedDict.TryGetValue(postDtos[i].Uri!, out var hydrated))
                            {
                                hydrated.Id = postDtos[i].Id;
                                hydrated.IsBookmarked = true;
                                hydrated.BookmarksCount = Math.Max(postDtos[i].BookmarksCount, 1);
                                postDtos[i] = hydrated;
                            }
                        }

                        // Persist fetched posts in background without launching heavy thread-crawl HTTP floods
                        var rawPostsJsonCopy = jsonContent;
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                using var scope = _scopeFactory.CreateScope();
                                var bgPostService = (PostService)scope.ServiceProvider.GetRequiredService<IPostService>();
                                var jObj = Newtonsoft.Json.Linq.JObject.Parse(rawPostsJsonCopy);
                                if (jObj["posts"] is Newtonsoft.Json.Linq.JArray postsArr)
                                {
                                    foreach (var pNode in postsArr)
                                    {
                                        await bgPostService.IngestPostNodeAsync(pNode, autoSave: false);
                                    }
                                    var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                                    await uow.CompleteAsync();
                                }
                            }
                            catch (Exception ex)
                            {
                                _logger.LogWarning(ex, "[GetBookmarkedPostsAsync] Background stub persistence failed");
                            }
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[GetBookmarkedPostsAsync] Remote stub hydration HTTP call failed");
            }
        }

        // 4. Lightweight single-scope enrichment for these paged posts (NO 21-query fanout, NO AppView lock)
        var dtoIds = postDtos.Select(p => p.Id).Where(id => id != Guid.Empty).Distinct().ToList();
        var authorIds = postDtos.Select(p => p.Author?.Id ?? Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToList();

        var userLikes = dtoIds.Count > 0
            ? await _unitOfWork.Likes.Query().AsNoTracking()
                .Where(l => l.UserId == userId && dtoIds.Contains(l.PostId))
                .ToDictionaryAsync(l => l.PostId, l => l.Uri ?? "local")
            : new Dictionary<Guid, string>();

        var userReposts = dtoIds.Count > 0
            ? await _unitOfWork.Reposts.Query().AsNoTracking()
                .Where(r => r.UserId == userId && dtoIds.Contains(r.PostId))
                .ToDictionaryAsync(r => r.PostId, r => r.Uri ?? "local")
            : new Dictionary<Guid, string>();

        var bookmarkCounts = dtoIds.Count > 0
            ? await _unitOfWork.Bookmarks.Query().AsNoTracking()
                .Where(b => dtoIds.Contains(b.PostId))
                .GroupBy(b => b.PostId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count)
            : new Dictionary<Guid, int>();

        var followingAuthorMap = authorIds.Count > 0
            ? await _unitOfWork.Follows.Query().AsNoTracking()
                .Where(f => f.FollowerId == userId && authorIds.Contains(f.FollowingId))
                .ToDictionaryAsync(f => f.FollowingId, f => f.Uri ?? "local")
            : new Dictionary<Guid, string>();

        foreach (var p in postDtos)
        {
            p.IsBookmarked = true;
            p.BookmarksCount = bookmarkCounts.TryGetValue(p.Id, out var bCnt)
                ? Math.Max(bCnt, Math.Max(p.BookmarksCount, 1))
                : Math.Max(p.BookmarksCount, 1);

            p.Viewer ??= new PostViewerDto();
            if (userLikes.TryGetValue(p.Id, out var likeUri))
            {
                p.IsLiked = true;
                p.Viewer.Like = likeUri;
            }
            if (userReposts.TryGetValue(p.Id, out var repostUri))
            {
                p.IsReposted = true;
                p.Viewer.Repost = repostUri;
            }

            if (p.Author != null && followingAuthorMap.TryGetValue(p.Author.Id, out var followUri))
            {
                p.Author.IsFollowing = true;
                p.Author.FollowingReference = followUri;
                p.Author.Viewer ??= new AuthorViewerDto();
                p.Author.Viewer.Following = followUri;
            }
        }

        var nextCursor = hasMore ? Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes((skip + take).ToString())) : null;
        var resultDto = new PagedPostDto { Posts = postDtos, Cursor = nextCursor };

        // 5. Cache result for 60 seconds (500ms cap)
        try
        {
            using var writeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            await _distributedCache.SetStringAsync(
                cacheKey,
                System.Text.Json.JsonSerializer.Serialize(resultDto),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(60) },
                writeCts.Token);
        }
        catch { }

        return resultDto;
    }

    /// <summary>
    /// Calls Bluesky AppView's getPosts with the user's OAuth token to get viewer.like / viewer.repost
    /// for each given AT-URI. Returns interaction statuses that may include native Bluesky likes/reposts
    /// not yet reflected in the local Likes/Reposts tables.
    /// </summary>
    public async Task<IEnumerable<PostInteractionStatusDto>> GetViewerStateFromAppViewAsync(Guid userId, IEnumerable<string> uris)
    {
        var normalizedUris = uris
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!normalizedUris.Any()) return Array.Empty<PostInteractionStatusDto>();

        var token = await _userService.GetOrRefreshBlueskyTokenAsync(userId);
        if (string.IsNullOrEmpty(token)) return Array.Empty<PostInteractionStatusDto>();

        var result = new List<PostInteractionStatusDto>();
        var remoteUris = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var canonicalToRaw = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        // [NEW] Robust Filtering: Skip local URIs and perform bulk DID lookup
        var handlesToLookup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawUri in normalizedUris)
        {
            if (rawUri.Contains(_localDomain) || rawUri.StartsWith("at://local/")) continue;
            
            var parts = rawUri.Split('/');
            if (parts.Length >= 5 && parts[0] == "at:" && !parts[2].StartsWith("did:"))
            {
                handlesToLookup.Add(parts[2]);
            }
        }

        var handleToDid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (handlesToLookup.Any())
        {
             var users = await _unitOfWork.Users.Query()
                .Where(u => handlesToLookup.Contains(u.Handle))
                .Select(u => new { u.Handle, u.Did })
                .ToListAsync();
             foreach (var u in users) if (!string.IsNullOrEmpty(u.Did)) handleToDid[u.Handle] = u.Did;
        }

        foreach (var rawUri in normalizedUris)
        {
            if (rawUri.Contains(_localDomain) || rawUri.StartsWith("at://local/")) continue;
            
            remoteUris.Add(rawUri);
            
            var parts = rawUri.Split('/');
            if (parts.Length >= 5 && parts[0] == "at:" && !parts[2].StartsWith("did:"))
            {
                var handle = parts[2];
                if (handleToDid.TryGetValue(handle, out var did))
                {
                    var canonical = $"at://{did}/app.bsky.feed.post/{parts.Last()}";
                    remoteUris.Add(canonical);
                    if (!canonicalToRaw.ContainsKey(canonical)) canonicalToRaw[canonical] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    canonicalToRaw[canonical].Add(rawUri);
                }
            }
        }

        if (!remoteUris.Any()) return Array.Empty<PostInteractionStatusDto>();

        try
        {
            using var client = _httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone-Backend");
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            foreach (var chunk in remoteUris.Chunk(25))
            {
                var queryStr = string.Join("&", chunk.Select(u => $"uris={Uri.EscapeDataString(u)}"));
                var baseUrl = !string.IsNullOrEmpty(token) ? "https://api.bsky.app" : "https://public.api.bsky.app";
                var response = await client.GetAsync($"{baseUrl}/xrpc/app.bsky.feed.getPosts?{queryStr}");

                if (!response.IsSuccessStatusCode && !string.IsNullOrEmpty(token))
                {
                    response = await client.GetAsync($"https://public.api.bsky.app/xrpc/app.bsky.feed.getPosts?{queryStr}");
                }

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("[GetViewerStateFromAppViewAsync] AppView getPosts failed with {Status}", response.StatusCode);
                    continue;
                }

                var json = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("posts", out var postsArray)) continue;

                foreach (var rp in postsArray.EnumerateArray())
                {
                    if (!rp.TryGetProperty("uri", out var uriProp)) continue;
                    var uri = uriProp.GetString();
                    if (string.IsNullOrEmpty(uri)) continue;
                    
                    var uriLower = uri.ToLower();

                    string? likeUri = null;
                    string? repostUri = null;

                    if (rp.TryGetProperty("viewer", out var viewer))
                    {
                        if (viewer.TryGetProperty("like", out var lv) && lv.ValueKind == JsonValueKind.String)
                            likeUri = lv.GetString();
                        if (viewer.TryGetProperty("repost", out var rv) && rv.ValueKind == JsonValueKind.String)
                            repostUri = rv.GetString();
                    }

                    var status = new PostInteractionStatusDto
                    {
                        Uri = uri, // This will be the DID-based canonical URI
                        Cid = rp.TryGetProperty("cid", out var cp) ? cp.GetString() : null,
                        Tid = uri.Split('/').LastOrDefault(),
                        IsLiked = !string.IsNullOrEmpty(likeUri),
                        IsReposted = !string.IsNullOrEmpty(repostUri),
                        IsBookmarked = false, // Not returned by AppView
                        LikeUri = likeUri,
                        RepostUri = repostUri,
                        LikesCount = rp.TryGetProperty("likeCount", out var lhc) ? lhc.GetInt32() : 0,
                        RepostsCount = rp.TryGetProperty("repostCount", out var rhc) ? rhc.GetInt32() : 0,
                        RepliesCount = rp.TryGetProperty("replyCount", out var rlhc) ? rlhc.GetInt32() : 0
                    };
                    result.Add(status);

                    // [NEW] If we requested a handle-based URI but AppView returned DID-based, 
                    // we MUST also return the status for the handle-based URI so the frontend can match it.
                    if (canonicalToRaw.TryGetValue(uriLower, out var raws))
                    {
                        foreach (var raw in raws)
                        {
                            result.Add(new PostInteractionStatusDto
                            {
                                Uri = raw,
                                Cid = status.Cid,
                                Tid = status.Tid,
                                IsLiked = status.IsLiked,
                                IsReposted = status.IsReposted,
                                IsBookmarked = false,
                                LikeUri = status.LikeUri,
                                RepostUri = status.RepostUri
                            });
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[GetViewerStateFromAppViewAsync] Error fetching viewer state for user {UserId}", userId);
        }

        return result;
    }

    public async Task<IEnumerable<PostInteractionStatusDto>> GetInteractionStatusesAsync(Guid userId, IEnumerable<string> uris)
    {
        var normalizedUris = uris
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Select(u => u.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!normalizedUris.Any())
        {
            return Array.Empty<PostInteractionStatusDto>();
        }

        var loweredUris = normalizedUris
            .Select(u => u.ToLowerInvariant())
            .ToList();
        var rkeys = loweredUris
            .Select(u => u.Split('/').LastOrDefault())
            .Where(rk => !string.IsNullOrWhiteSpace(rk))
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var validTidRkeys = rkeys
            .Where(rk => rk.Length <= 20)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Seek Posts by Tid (nvarchar(20) unique index) FIRST so remote feeds never scan Posts.Uri.
        var matchedPosts = validTidRkeys.Count > 0
            ? await _unitOfWork.Posts.Query()
                .AsNoTracking()
                .Where(p => validTidRkeys.Contains(p.Tid))
                .Select(p => new { p.Id, p.Uri, p.Tid, p.AuthorId, p.BookmarksCount })
                .ToListAsync()
            : new();

        var seenPostIds = matchedPosts.Select(p => p.Id).ToHashSet();
        var nonTidUriCandidates = normalizedUris
            .Where(u =>
            {
                var rk = u.Split('/').LastOrDefault();
                return string.IsNullOrWhiteSpace(rk) || rk.Length > 20;
            })
            .SelectMany(u => new[] { u, u.ToLowerInvariant() })
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (nonTidUriCandidates.Count > 0)
        {
            var byUriPosts = await _unitOfWork.Posts.Query()
                .AsNoTracking()
                .Where(p => p.Uri != null && nonTidUriCandidates.Contains(p.Uri))
                .Select(p => new { p.Id, p.Uri, p.Tid, p.AuthorId, p.BookmarksCount })
                .ToListAsync();

            foreach (var p in byUriPosts)
            {
                if (seenPostIds.Add(p.Id))
                    matchedPosts.Add(p);
            }
        }

        var matchedIds = matchedPosts.Select(p => p.Id).Distinct().ToList();
        var matchedPostLookup = matchedPosts
            .GroupBy(p => p.Id)
            .ToDictionary(g => g.Key, g => g.First());

        // Direct Clustered PK seeks (UserId, PostId) with NO Posts JOIN and NO OR predicates
        var likesByPostId = matchedIds.Count > 0
            ? await _unitOfWork.Likes.Query()
                .AsNoTracking()
                .Where(l => l.UserId == userId && matchedIds.Contains(l.PostId))
                .Select(l => new { l.PostId, l.Tid, LikeUri = l.Uri })
                .ToListAsync()
            : new();

        var repostsByPostId = matchedIds.Count > 0
            ? await _unitOfWork.Reposts.Query()
                .AsNoTracking()
                .Where(r => r.UserId == userId && matchedIds.Contains(r.PostId))
                .Select(r => new { r.PostId, r.Tid, RepostUri = r.Uri })
                .ToListAsync()
            : new();

        var bookmarksByPostId = matchedIds.Count > 0
            ? await _unitOfWork.Bookmarks.Query()
                .AsNoTracking()
                .Where(b => b.UserId == userId && matchedIds.Contains(b.PostId))
                .Select(b => new { b.PostId, b.Tid })
                .ToListAsync()
            : new();

        var likes = likesByPostId
            .Select(l =>
            {
                matchedPostLookup.TryGetValue(l.PostId, out var mp);
                return new { l.PostId, Uri = mp?.Uri, Tid = l.Tid, LikeUri = l.LikeUri };
            })
            .ToList();

        var reposts = repostsByPostId
            .Select(r =>
            {
                matchedPostLookup.TryGetValue(r.PostId, out var mp);
                return new { r.PostId, Uri = mp?.Uri, Tid = r.Tid, RepostUri = r.RepostUri };
            })
            .ToList();

        var bookmarks = bookmarksByPostId
            .Select(b =>
            {
                matchedPostLookup.TryGetValue(b.PostId, out var mp);
                return new { b.PostId, Uri = mp?.Uri, Tid = b.Tid, PostTid = mp?.Tid };
            })
            .ToList();

        var likeByUri = likes
            .Where(x => !string.IsNullOrWhiteSpace(x.Uri))
            .GroupBy(x => x.Uri!.ToLowerInvariant(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().LikeUri, StringComparer.OrdinalIgnoreCase);
        var likeByTid = likes
            .Where(x => !string.IsNullOrWhiteSpace(x.Tid))
            .GroupBy(x => x.Tid!.ToLowerInvariant(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().LikeUri, StringComparer.OrdinalIgnoreCase);
        var likeByPostId = likes
            .GroupBy(x => x.PostId)
            .ToDictionary(g => g.Key, g => g.First().LikeUri);

        var repostByUri = reposts
            .Where(x => !string.IsNullOrWhiteSpace(x.Uri))
            .GroupBy(x => x.Uri!.ToLowerInvariant(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().RepostUri, StringComparer.OrdinalIgnoreCase);
        var repostByTid = reposts
            .Where(x => !string.IsNullOrWhiteSpace(x.Tid))
            .GroupBy(x => x.Tid!.ToLowerInvariant(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().RepostUri, StringComparer.OrdinalIgnoreCase);
        var repostByPostId = reposts
            .GroupBy(x => x.PostId)
            .ToDictionary(g => g.Key, g => g.First().RepostUri);

        var bookmarkedUris = bookmarks
            .Where(x => !string.IsNullOrWhiteSpace(x.Uri))
            .Select(x => x.Uri!.ToLowerInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var bookmarkedTids = bookmarks
            .SelectMany(x => new[] { x.Tid, x.PostTid })
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t!.ToLowerInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var bookmarkedPostIds = bookmarks
            .Select(x => x.PostId)
            .ToHashSet();

        var postByUri = matchedPosts
            .Where(p => !string.IsNullOrWhiteSpace(p.Uri))
            .GroupBy(p => p.Uri!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var postByTid = matchedPosts
            .Where(p => !string.IsNullOrWhiteSpace(p.Tid))
            .GroupBy(p => p.Tid!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var result = new List<PostInteractionStatusDto>(normalizedUris.Count);
        foreach (var originalUri in normalizedUris)
        {
            var loweredUri = originalUri.ToLowerInvariant();
            var rkey = loweredUri.Split('/').LastOrDefault();

            var matchedPost =
                (!string.IsNullOrWhiteSpace(loweredUri) && postByUri.TryGetValue(loweredUri, out var byUri)) ? byUri :
                (!string.IsNullOrWhiteSpace(rkey) && postByTid.TryGetValue(rkey!, out var byTid)) ? byTid :
                null;

            var likeUri =
                (likeByUri.TryGetValue(loweredUri, out var byUriLike) ? byUriLike : null) ??
                (!string.IsNullOrWhiteSpace(rkey) && likeByTid.TryGetValue(rkey!, out var byTidLike) ? byTidLike : null) ??
                (matchedPost != null && likeByPostId.TryGetValue(matchedPost.Id, out var byIdLike) ? byIdLike : null);

            var repostUri =
                (repostByUri.TryGetValue(loweredUri, out var byUriRepost) ? byUriRepost : null) ??
                (!string.IsNullOrWhiteSpace(rkey) && repostByTid.TryGetValue(rkey!, out var byTidRepost) ? byTidRepost : null) ??
                (matchedPost != null && repostByPostId.TryGetValue(matchedPost.Id, out var byIdRepost) ? byIdRepost : null);

            var isBookmarked =
                bookmarkedUris.Contains(loweredUri) ||
                (!string.IsNullOrWhiteSpace(rkey) && bookmarkedTids.Contains(rkey!)) ||
                (matchedPost != null && bookmarkedPostIds.Contains(matchedPost.Id));

            result.Add(new PostInteractionStatusDto
            {
                // CRITICAL: Return the requested URI so the frontend can match it as a key
                Uri = originalUri, 
                Tid = rkey, // Always return the Tid for robust frontend fallback
                IsLiked = !string.IsNullOrWhiteSpace(likeUri),
                IsReposted = !string.IsNullOrWhiteSpace(repostUri),
                IsBookmarked = isBookmarked,
                BookmarksCount = matchedPost?.BookmarksCount ?? 0,
                LikeUri = likeUri,
                RepostUri = repostUri
            });
        }

        return result;
    }

    public async Task<IEnumerable<PostDto>> SearchPostsDBAsync(string query, Guid? viewerId = null, int limit = 20, int offset = 0)
    {
        List<Post> posts = new List<Post>();
        try
        {
            var lowerQuery = query.ToLower();

            // 1. Try Primary Elasticsearch Search
            var postIds = await _searchService.SearchPostsAsync(query, offset, limit);
            if (postIds.Any())
            {
                posts = await _unitOfWork.Posts.Query()
                    .AsNoTracking()
                    .Include(p => p.Author)
                    .Include(p => p.PostMedia)
                    .Include(p => p.LinkPreview)
                    .Include(p => p.Hashtags)
                    .AsSplitQuery()
                    .Where(p => postIds.Contains(p.Id) && (p.IsDeleted == false || p.IsDeleted == null))
                    .ToListAsync();
                
                // Maintain relevance order
                posts = postIds.Select(id => posts.FirstOrDefault(p => p.Id == id))
                               .Where(p => p != null)
                               .Cast<Post>()
                               .ToList();
            }

            // 2. If hashtag, and no ES results yet, try ES specifically for the tag
            if (!posts.Any() && lowerQuery.StartsWith("#") && lowerQuery.Length > 1)
            {
                try
                {
                    var esIds = await _searchService.SearchPostsAsync(lowerQuery, offset, limit);
                    if (esIds.Any())
                    {
                        posts = await _unitOfWork.Posts.Query()
                            .AsNoTracking()
                            .Include(p => p.Author)
                            .Include(p => p.PostMedia)
                            .Include(p => p.LinkPreview)
                            .Include(p => p.Hashtags)
                            .AsSplitQuery()
                            .Where(p => (p.IsDeleted == false || p.IsDeleted == null) && esIds.Contains(p.Id))
                            .OrderByDescending(p => p.CreatedAt)
                            .ToListAsync();
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[SearchPostsDBAsync] Secondary ES search failed for {Query}", lowerQuery);
                }
            }

            // 3. EMERGENCY FALLBACK to SQL
            if (!posts.Any())
            {
                _logger.LogWarning("[SearchPostsDBAsync] Search index empty/offline. Using SQL fallback for: {Query}", query);
                if (lowerQuery.StartsWith("#") && lowerQuery.Length > 1)
                {
                    var tag = lowerQuery.Substring(1);
                    posts = await _unitOfWork.Posts.Query()
                        .AsNoTracking()
                        .Include(p => p.Author)
                        .Include(p => p.PostMedia)
                        .Include(p => p.LinkPreview)
                        .Include(p => p.Hashtags)
                        .AsSplitQuery()
                        .Where(p => (p.IsDeleted == false || p.IsDeleted == null) && 
                                    p.Hashtags.Any(h => h.Name == tag || h.Slug == tag))
                        .OrderByDescending(p => p.CreatedAt)
                        .Skip(offset)
                        .Take(limit)
                        .ToListAsync();
                }
                else
                {
                    posts = await _unitOfWork.Posts.Query()
                        .AsNoTracking()
                        .Include(p => p.Author)
                        .Include(p => p.PostMedia)
                        .Include(p => p.LinkPreview)
                        .Include(p => p.Hashtags)
                        .AsSplitQuery()
                        .Where(p => (p.IsDeleted == false || p.IsDeleted == null) &&
                                    (p.Content != null && p.Content.ToLower().Contains(lowerQuery)))
                        .OrderByDescending(p => p.CreatedAt)
                        .Skip(offset)
                        .Take(limit)
                        .ToListAsync();
                }
            }

            var token = viewerId.HasValue && viewerId != Guid.Empty ? await _userService.GetOrRefreshBlueskyTokenAsync(viewerId.Value) : null;
            var postDtos = posts.Select(MapToDto).ToList();
            return await EnrichAndFilterPostsAsync(postDtos, viewerId ?? Guid.Empty, token, false, true, !string.IsNullOrEmpty(token));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[SearchPostsDBAsync] Search service failed: {Msg}", ex.Message);
            return new List<PostDto>();
        }
    }

    public PostDto MapToDto(Post post)
    {
        try
        {
            if (post == null)
            {
                _logger.LogWarning("[MapToDto] Post object is null!");
                return new PostDto();
            }
            return MapToDto(post, true, true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[MapToDto] Error mapping Post {PostId}: {Message}", post?.Id, ex.Message);
            return new PostDto { Id = post?.Id ?? Guid.Empty, Content = post?.Content ?? "" };
        }
    }

    private PostDto MapToDto(Post post, bool includeQuote, bool includeParent)
    {
        var dto = new PostDto
        {
            Id = post.Id,
            Tid = post.Tid,
            Content = post.Content,
            Facets = string.IsNullOrEmpty(post.FacetsJson) 
                ? new List<FacetDto>() 
                : System.Text.Json.JsonSerializer.Deserialize<List<FacetDto>>(post.FacetsJson, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new List<FacetDto>(),
            CreatedAt = post.CreatedAt.HasValue ? DateTime.SpecifyKind(post.CreatedAt.Value, DateTimeKind.Utc) : (DateTime?)null,
            EditedAt = post.EditedAt.HasValue ? DateTime.SpecifyKind(post.EditedAt.Value, DateTimeKind.Utc) : (DateTime?)null,
            Author = post.Author == null ? new AuthorDto { Id = post.AuthorId, Username = "unknown", Handle = "unknown" } : new AuthorDto
            {
                Id = post.Author.Id,
                Username = post.Author.Username,
                Handle = post.Author.Handle,
                DisplayName = post.Author.DisplayName,
                AvatarUrl = post.Author.AvatarUrl,
                IsFollowing = false, // Default
                IsVerified = post.Author.IsVerified,
                Did = post.Author.Did,
                Labels = !string.IsNullOrEmpty(post.Author.Labels) ? post.Author.Labels.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList() : new List<string>()
            },
            ImageUrls = (post.PostMedia ?? Enumerable.Empty<PostMedium>()).Where(m => m.Type == "image").Select(m => m.Url).ToList(),
            Media = (post.PostMedia ?? Enumerable.Empty<PostMedium>()).OrderBy(m => m.Position ?? 0).Select(m => new MediaDto
            {
                Id = m.Id,
                Url = m.Url,
                AltText = m.AltText,
                Type = m.Type,
                ThumbnailUrl = m.ThumbnailUrl,
                Cid = m.Cid
            }).ToList(),
            VideoUrl = (post.PostMedia ?? Enumerable.Empty<PostMedium>()).FirstOrDefault(m => m.Type == "video")?.Url,
            LikesCount = post.LikesCount ?? 0,
            RepostsCount = post.RepostsCount ?? 0,
            RepliesCount = post.RepliesCount ?? 0,
            QuotesCount = post.QuotesCount ?? 0,
            BookmarksCount = post.BookmarksCount,
            ReplyToPostId = post.ReplyToPost?.Tid ?? post.ReplyToPost?.Uri ?? post.ReplyToPostId?.ToString(),
            ReplyToHandle = post.ReplyToPost?.Author?.Handle,
            RootPostId = post.RootPost?.Tid ?? post.RootPost?.Uri ?? post.RootPostId?.ToString(),
            IsLiked = false,
            IsBookmarked = false,
            IsReposted = false,
            LinkPreview = post.LinkPreview == null ? null : new LinkPreviewDto
            {
                Url = post.LinkPreview.Url,
                Title = post.LinkPreview.Title,
                Description = post.LinkPreview.Description,
                Image = post.LinkPreview.Image,
                Domain = post.LinkPreview.Domain
            },
            Tags = post.Hashtags?.Select(h => h.Name).ToList() ?? new List<string>(),
            Interests = post.Interests?.Select(i => i.Name).ToList() ?? new List<string>(),
            ReplyRestriction = post.ReplyRestriction ?? "anyone",
            AllowQuotes = post.AllowQuotes ?? true,
            Language = post.Language,
            IsDeleted = post.IsDeleted ?? false,
            QuotePostId = post.QuotePost?.Tid ?? post.QuotePostId?.ToString(), // Use TID for frontend matching if available
            QuotePost = (includeQuote && post.QuotePost != null) ? MapToDto(post.QuotePost, false, false) : null,
            ParentPost = (includeParent && post.ReplyToPost != null) ? MapToDto(post.ReplyToPost, false, false) : null,
            CanReply = true, // Default
            Labels = !string.IsNullOrEmpty(post.Labels) ? post.Labels.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList() : new List<string>(),
            // AT-Protocol URI and authoritative CID.
            // If the post has a DID and Tid, we construct a canonical AT-URI.
            // Otherwise we fall back to a local synthetic URI based on the ID.
            Uri = !string.IsNullOrEmpty(post.Author?.Did) && !string.IsNullOrEmpty(post.Tid)
                ? $"at://{post.Author.Did}/app.bsky.feed.post/{post.Tid}"
                : post.Uri ?? $"at://local/app.bsky.feed.post/{post.Id}",
            
            // CID: If stored in DB, use it; otherwise use GUID (to be refreshed by EnrichAndFilter)
            Cid = post.Cid ?? post.Id.ToString(),
            Viewer = new PostViewerDto()
        };

        dto.IsLinkPreviewPending = dto.LinkPreview == null && 
                                  dto.Facets != null && 
                                  dto.Facets.Any(f => f.Features != null && f.Features.Any(feat => feat.Type == "app.bsky.richtext.facet#link"));

        if (post.Author != null)
        {
            dto.Author.Viewer = new AuthorViewerDto();
        }

        return dto;
    }

    private void MapEmbedToDto(PostDto dto, JsonElement embed)
    {
        if (embed.ValueKind == JsonValueKind.Null) return;

        string? type = embed.TryGetProperty("$type", out var t) ? t.GetString() : null;

        if (type == "app.bsky.embed.images#view" || embed.TryGetProperty("images", out _))
        {
            var images = new List<string>();
            var media = new List<MediaDto>();
            if (embed.TryGetProperty("images", out var imgs))
            {
                foreach (var img in imgs.EnumerateArray())
                {
                    string thumb = img.TryGetProperty("thumb", out var th) ? th.GetString() ?? "" : "";
                    string full = img.TryGetProperty("fullsize", out var f) ? f.GetString() ?? "" : "";
                    string alt = img.TryGetProperty("alt", out var a) ? a.GetString() ?? "" : "";
                    
                    images.Add(full);
                    media.Add(new MediaDto
                    {
                        Url = string.IsNullOrEmpty(full) ? thumb : full,
                        ThumbnailUrl = thumb,
                        AltText = alt,
                        Type = "image",
                        Cid = img.TryGetProperty("cid", out var c) ? c.GetString() : null
                    });
                }
            }
            dto.ImageUrls = images;
            dto.Media = media;
        }
        else if (type == "app.bsky.embed.video#view" || embed.TryGetProperty("playlist", out _))
        {
            dto.VideoUrl = embed.TryGetProperty("playlist", out var p) ? p.GetString() : null;
            if (embed.TryGetProperty("thumbnail", out var th))
            {
                var thumbnail = th.GetString() ?? "";
                dto.Media = new List<MediaDto> { 
                    new MediaDto { 
                        Url = dto.VideoUrl ?? thumbnail, 
                        ThumbnailUrl = thumbnail,
                        Type = "video",
                        AltText = embed.TryGetProperty("alt", out var a) ? a.GetString() : null
                    } 
                };
            }
        }
        else if (type == "app.bsky.embed.external#view" || embed.TryGetProperty("external", out _))
        {
            if (embed.TryGetProperty("external", out var ext))
            {
                dto.LinkPreview = new LinkPreviewDto
                {
                    Url = ext.TryGetProperty("uri", out var u) ? u.GetString() ?? "" : "",
                    Title = ext.TryGetProperty("title", out var ti) ? ti.GetString() ?? "" : "",
                    Description = ext.TryGetProperty("description", out var ds) ? ds.GetString() ?? "" : "",
                    Image = ext.TryGetProperty("thumb", out var th) ? th.GetString() : null,
                    Domain = "" // Calculated on frontend or here
                };
                if (!string.IsNullOrEmpty(dto.LinkPreview.Url))
                {
                    try { dto.LinkPreview.Domain = new Uri(dto.LinkPreview.Url).Host; } catch { }
                }
            }
        }
        else if (type == "app.bsky.embed.record#view" || (type == null && embed.TryGetProperty("record", out var r) && r.TryGetProperty("$type", out var rt) && rt.GetString() == "app.bsky.feed.defs#postView"))
        {
            if (embed.TryGetProperty("record", out var rec))
            {
                dto.QuotePost = MapBlueskyPost(rec);
            }
        }
        else if (type == "app.bsky.embed.recordWithMedia#view" || embed.TryGetProperty("media", out _))
        {
            if (embed.TryGetProperty("media", out var media))
            {
                MapEmbedToDto(dto, media);
            }
            if (embed.TryGetProperty("record", out var rec))
            {
                // The 'record' property here is often an app.bsky.embed.record#view
                if (rec.TryGetProperty("record", out var innerRec))
                {
                     dto.QuotePost = MapBlueskyPost(innerRec);
                }
                else
                {
                     dto.QuotePost = MapBlueskyPost(rec);
                }
            }
        }
    }

    public string GenerateTid()
    {
        return ProtocolUtils.GenerateTid();
    }

    private async Task<bool> IsUserMentionedAsync(Post post, Guid userId)
    {
        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        return await IsUserMentionedAsync(post.Content, user?.Handle);
    }

    private Task<bool> IsUserMentionedAsync(string? content, string? handle)
    {
        if (string.IsNullOrEmpty(handle) || string.IsNullOrEmpty(content)) return Task.FromResult(false);

        var lowerContent = content.ToLower();
        var lowerHandle = handle.ToLower();

        bool isMentioned = Regex.IsMatch(lowerContent, $@"\B@{Regex.Escape(lowerHandle)}\b", RegexOptions.IgnoreCase);
        if (!isMentioned && lowerHandle.Contains("."))
        {
            var prefix = lowerHandle.Split('.')[0];
            isMentioned = Regex.IsMatch(lowerContent, $@"\B@{Regex.Escape(lowerHandle.Split('.')[0])}\b", RegexOptions.IgnoreCase);
        }
        return Task.FromResult(isMentioned);
    }

        public async Task<(string path, string cid, string? thumbnail)> SaveBlobAsync(Stream stream, string contentType, string folder)
        {
            const int bufferSize = 131072; // 128KB buffer size for 2x-3x speedup on large uploads
            const long maxVideoSizeBytes = 314572800; // 300MB

            // Enforce file size limit for video uploads (300MB max)
            if (!string.IsNullOrEmpty(contentType) && contentType.StartsWith("video/"))
            {
                if (stream.CanSeek && stream.Length > maxVideoSizeBytes)
                {
                    throw new InvalidOperationException("Video file size exceeds maximum limit of 300MB.");
                }
            }

            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, bufferSize);
            var data = ms.ToArray();

            if (!string.IsNullOrEmpty(contentType) && contentType.StartsWith("video/") && data.Length > maxVideoSizeBytes)
            {
                throw new InvalidOperationException("Video file size exceeds maximum limit of 300MB.");
            }

            // PROACTIVE COMPRESSION: If > 1MB and image, compress before generating CID and saving
            if (!string.IsNullOrEmpty(contentType) && contentType.StartsWith("image/") && data.Length > 1024 * 1024 && !contentType.Contains("gif"))
            {
                try {
                    using var imgStream = new MemoryStream(data);
                    using var image = await Image.LoadAsync(imgStream);
                    
                    // progressive quality reduction
                    int quality = 85;
                    while (data.Length > 1024 * 1024 && quality > 10)
                    {
                        using var outMs = new MemoryStream();
                        await image.SaveAsJpegAsync(outMs, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = quality });
                        data = outMs.ToArray();
                        quality -= 15;
                    }
                } catch { }
            }

            var cid = ProtocolUtils.GenerateCid(data, 0x55); 

            var extension = (contentType ?? "image/jpeg") switch
            {
                "image/jpeg" => ".jpg",
                "image/png" => ".png",
                "image/webp" => ".webp",
                "video/mp4" => ".mp4",
                "video/quicktime" => ".mov",
                "video/webm" => ".webm",
                "video/x-matroska" => ".mkv",
                _ when contentType?.StartsWith("video/") == true => ".mp4",
                _ => ".bin"
            };

            var uploadsRoot = Path.Combine(_environment.WebRootPath ?? "wwwroot", "uploads", folder);
            if (!Directory.Exists(uploadsRoot)) Directory.CreateDirectory(uploadsRoot);

            var fileName = $"{cid}{extension}";
            var filePath = Path.Combine(uploadsRoot, fileName);

            if (!File.Exists(filePath))
            {
                var tempPath = filePath + ".tmp";
                using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize, useAsync: true))
                {
                    await fs.WriteAsync(data, 0, data.Length);
                }
                if (File.Exists(filePath)) File.Delete(tempPath); // Handle rare race condition where another task finished first
                else File.Move(tempPath, filePath);
            }

            string? thumbnailPath = null;
            if (!string.IsNullOrEmpty(contentType) && contentType.StartsWith("image/"))
            {
                thumbnailPath = await GenerateThumbnailAsync(filePath);
            }

            return ($"/uploads/{folder}/{fileName}", cid, thumbnailPath);
        }

        private async Task<(string path, string cid, string? thumbnail)> SaveFileAsync(IFormFile file, string folder)
        {
            if (file == null) throw new ArgumentNullException(nameof(file), "File cannot be null.");
            using var stream = file.OpenReadStream();
            return await SaveBlobAsync(stream, file.ContentType, folder);
        }

    private async Task<bool> ShouldCreateNotificationAsync(Guid userId, string type)
    {
        try
        {
            var settings = await _unitOfWork.UserSettings.Query()
                .FirstOrDefaultAsync(s => s.UserId == userId);

            if (settings == null) return true;

            return type switch
            {
                "like" => (settings.NotifyLikes ?? true) && (settings.InAppNotifyLikes ?? true),
                "repost" => (settings.NotifyReposts ?? true) && (settings.InAppNotifyReposts ?? true),
                "reply" => (settings.NotifyReplies ?? true) && (settings.InAppNotifyReplies ?? true),
                "mention" => (settings.NotifyMentions ?? true) && (settings.InAppNotifyMentions ?? true),
                "quote" => (settings.NotifyQuotes ?? true) && (settings.InAppNotifyQuotes ?? true),
                "follow" => (settings.NotifyFollowers ?? true) && (settings.InAppNotifyFollowers ?? true),
                "activity" => (settings.NotifyActivity ?? true) && (settings.InAppNotifyActivity ?? true),
                "like_of_repost" => (settings.NotifyLikesOfReposts ?? true) && (settings.InAppNotifyLikesOfReposts ?? true),
                "repost_of_repost" => (settings.NotifyRepostsOfReposts ?? true) && (settings.InAppNotifyRepostsOfReposts ?? true),
                "others" => (settings.NotifyOthers ?? true) && (settings.InAppNotifyOthers ?? true),
                _ => (settings.NotifyOthers ?? true) && (settings.InAppNotifyOthers ?? true)
            };
        }
        catch (Exception ex)
        {
            System.Console.WriteLine($"[PostService] ShouldCreateNotificationAsync: Error fetching UserSettings for {userId}: {ex.Message}. Returning true by default.");
            return true;
        }
    }

    private async Task SendNotificationAsync(Guid notificationId)
    {
        var savedNotification = await _unitOfWork.Notifications.Query()
            .Include(n => n.Sender)
            .FirstOrDefaultAsync(n => n.Id == notificationId);

        if (savedNotification != null)
        {
            var notificationDto = new NotificationDto(
                savedNotification.Id,
                $"at://local/app.bsky.notification.event/{savedNotification.Tid}",
                "pseudo-cid-" + savedNotification.Id,
                savedNotification.Type ?? "like",
                savedNotification.Type ?? "like",
                null,
                new UserDto(
                    savedNotification.Sender.Id,
                    savedNotification.Sender.Username,
                    savedNotification.Sender.Handle,
                    savedNotification.Sender.Email,
                    savedNotification.Sender.DisplayName,
                    savedNotification.Sender.AvatarUrl,
                    savedNotification.Sender.CoverImageUrl,
                    savedNotification.Sender.Bio,
                    savedNotification.Sender.Location,
                    savedNotification.Sender.Website,
                    savedNotification.Sender.DateOfBirth,
                    savedNotification.Sender.FollowersCount,
                    savedNotification.Sender.FollowingCount,
                    savedNotification.Sender.PostsCount,
                    savedNotification.Sender.Role,
                    null,
                    savedNotification.Sender.IsVerified,
                    savedNotification.Sender.Did
                ),
                savedNotification.PostId?.ToString(),
                savedNotification.Post?.Author?.Handle,
                savedNotification.ListId,
                savedNotification.Title,
                savedNotification.Content,
                savedNotification.IsRead ?? false,
                DateTime.SpecifyKind(savedNotification.CreatedAt ?? DateTime.UtcNow, DateTimeKind.Utc)
            );

            await _hubContext.Clients.Group($"user-{savedNotification.RecipientId}")
                .SendAsync("ReceiveNotification", notificationDto);
        }
    }

    public async Task<IEnumerable<PostDto>> GetPostsByTagAsync(string tag, Guid? viewerId = null, int limit = 20, int offset = 0, CancellationToken ct = default)
    {
        var resultList = new List<PostDto>();

        try
        {
            // [FIX] searchPosts requires authentication - public.api.bsky.app returns 403
            // Always attempt to get a viewer token; fall back to any available system token
            string? viewerToken = null;
            if (viewerId.HasValue && viewerId.Value != Guid.Empty)
            {
                viewerToken = await _userService.GetOrRefreshBlueskyTokenAsync(viewerId.Value);
            }

            // If still no token, try to get one from cache for any logged-in user
            if (string.IsNullOrEmpty(viewerToken))
            {
                viewerToken = await _distributedCache.GetStringAsync("BlueskySystemToken");
            }

            var hostname = string.IsNullOrEmpty(viewerToken) ? "public.api.bsky.app" : "api.bsky.app";

            using var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(8);
            client.DefaultRequestHeaders.Add("User-Agent", "BSkyClone/1.0");
            if (!string.IsNullOrEmpty(viewerToken))
            {
                client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", viewerToken);
            }

            // Use q=#tag format (standard Bluesky search syntax)
            var encodedQ = Uri.EscapeDataString("#" + tag);
            string searchUrl = $"https://{hostname}/xrpc/app.bsky.feed.searchPosts?q={encodedQ}&limit={limit}";
            
            _logger.LogInformation("[GetPostsByTagAsync] Searching for #{Tag} via {Url}", tag, searchUrl);
            var response = await client.GetAsync(searchUrl);
            if (response.IsSuccessStatusCode)
            {
                var content = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(content);
                if (doc.RootElement.TryGetProperty("posts", out var postsArray))
                {
                    foreach (var postEl in postsArray.EnumerateArray())
                    {
                        var mapped = MapBlueskyPost(postEl);
                        if (mapped != null) resultList.Add(mapped);
                    }
                }
                _logger.LogInformation("[GetPostsByTagAsync] Found {Count} posts for #{Tag} via remote search", resultList.Count, tag);
            }
            else
            {
                var errBody = await response.Content.ReadAsStringAsync();
                _logger.LogWarning("[GetPostsByTagAsync] Search API failed: {StatusCode} for tag {Tag}. Body: {Body}", response.StatusCode, tag, errBody[..Math.Min(200, errBody.Length)]);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[GetPostsByTagAsync] Exception (timeout?) fetching remote tags for {Tag}: {Msg}", tag, ex.Message);
        }

        // [OPTIMIZATION] Merge with local results from Elasticsearch
        try
        {
            var localPostIds = await _searchService.SearchPostsAsync("#" + tag, 0, limit);
            if (localPostIds.Any())
            {
                var localPosts = await _unitOfWork.Posts.Query()
                    .Where(p => localPostIds.Contains(p.Id) && (p.IsDeleted == false || p.IsDeleted == null))
                    .Include(p => p.Author)
                    .Include(p => p.PostMedia)
                    .Include(p => p.LinkPreview)
                    .OrderByDescending(p => p.CreatedAt)
                    .ToListAsync();

                foreach (var lp in localPosts)
                {
                    if (!resultList.Any(r => r.Uri == lp.Uri))
                    {
                        resultList.Add(MapToDto(lp));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[GetPostsByTagAsync] Local ES search failed for tag {Tag}", tag);
        }

        if (!resultList.Any())
        {
            // [OPTIMIZATION] Fallback to Elasticsearch search
            var postIds = await _searchService.SearchPostsAsync("#" + tag, offset, limit);
            
            List<Post> posts;
            if (postIds.Any())
            {
                posts = await _unitOfWork.Posts.Query()
                    .Where(p => postIds.Contains(p.Id) && (p.IsDeleted == false || p.IsDeleted == null))
                    .Include(p => p.Author)
                    .Include(p => p.PostMedia)
                    .Include(p => p.LinkPreview)
                    .OrderByDescending(p => p.CreatedAt)
                    .ToListAsync();
            }
            else
            {
                // [EMERGENCY FALLBACK] Optimized SQL search via Hashtags junction table
                _logger.LogWarning("[GetPostsByTagAsync] Search index empty/offline. Using optimized SQL fallback for tag: {Tag}", tag);
                posts = await _unitOfWork.Posts.Query()
                    .Where(p => (p.IsDeleted == false || p.IsDeleted == null) && 
                                p.Hashtags.Any(h => h.Name == tag || h.Slug == tag))
                    .Include(p => p.Author)
                    .Include(p => p.PostMedia)
                    .Include(p => p.LinkPreview)
                    .OrderByDescending(p => p.CreatedAt)
                    .Skip(offset)
                    .Take(limit)
                    .ToListAsync();
            }

            var dtos = posts.Select(p => MapToDto(p)).ToList();
            return await EnrichAndFilterPostsAsync(dtos, viewerId ?? Guid.Empty);
        }

        // Apply interaction enrichment
        return await EnrichAndFilterPostsAsync(resultList, viewerId ?? Guid.Empty);
    }

    public async Task<IEnumerable<PostDto>> GetDiscoverPostsAsync(Guid userId, int limit = 50, int skip = 0, bool bypassCache = false)
    {
        var cacheKey = $"posts:discover:{userId}:{limit}:{skip}";
        if (!bypassCache)
        {
            var cachedResult = await _cacheService.GetAsync<IEnumerable<PostDto>>(cacheKey);
            if (cachedResult != null) return cachedResult;
        }

        // 1. Get user interests
        List<string> userInterests = new();
        try
        {
            var userSettings = await _unitOfWork.Users.Query()
                .Where(u => u.Id == userId)
                .Select(u => u.UserSetting)
                .FirstOrDefaultAsync();

            if (userSettings?.SelectedInterests != null)
            {
                userInterests = System.Text.Json.JsonSerializer.Deserialize<List<string>>(userSettings.SelectedInterests) ?? new();
            }
        }
        catch (Exception ex)
        {
            System.Console.WriteLine($"[PostService] GetDiscoverPostsAsync: Error fetching UserSettings for {userId}: {ex.Message}");
        }

        // Fallback: If no interests, just show trending
        if (!userInterests.Any())
        {
            return await GetTrendingPosts24hAsync(userId, limit, skip, bypassCache);
        }

        var mutedAccounts = await _unitOfWork.Mutes.GetMutedAccountsAsync(userId);
        var mutedUserIds = mutedAccounts.Select(m => m.MutedUserId).ToList();

        var blockedUserIds = await _unitOfWork.Blocks.GetBlockedUserIdsAsync(userId);
        var blockedByUserIds = await _unitOfWork.Blocks.Query()
            .Where(b => b.BlockedUserId == userId)
            .Select(b => b.UserId)
            .ToListAsync();

        var optOutUserIds = await _unitOfWork.UserSettings.Query()
            .Where(s => s.HideFromDiscover == true)
            .Select(s => s.UserId)
            .ToListAsync();

        if (optOutUserIds.Any())
        {
            var followingUserIds = await _unitOfWork.Follows.Query()
                .Where(f => f.FollowerId == userId)
                .Select(f => f.FollowingId)
                .ToListAsync();

            var nonFollowedOptOutUserIds = optOutUserIds.Where(id => !followingUserIds.Contains(id)).ToList();
            if (nonFollowedOptOutUserIds.Any())
            {
                mutedUserIds.AddRange(nonFollowedOptOutUserIds);
            }
        }

        // 2. Fetch a pool of recent posts (expand search window if they have interests)
        var poolCutoff = DateTime.UtcNow.AddDays(-7); // Expand to 7 days to find more interest matches
        List<Post> postPool;
        try
        {
            postPool = await _unitOfWork.Posts.Query()
                .Where(p => p.CreatedAt >= poolCutoff && (p.IsDeleted == false || p.IsDeleted == null) && p.ReplyToPostId == null)
                .Where(p => !string.IsNullOrEmpty(p.Content)) // Only serve posts with actual content
                .Where(p => p.AuthorId != userId) // EXCLUDE USER'S OWN POSTS FROM DISCOVER
                .Where(p =>
                    !mutedUserIds.Contains(p.AuthorId) &&
                    !blockedUserIds.Contains(p.AuthorId) &&
                    !blockedByUserIds.Contains(p.AuthorId))
                .Include(p => p.Author)
                .Include(p => p.PostMedia)
                .Include(p => p.LinkPreview)
                .Include(p => p.ReplyToPost).ThenInclude(rp => rp!.Author)
                .Include(p => p.QuotePost).ThenInclude(qp => qp!.Author)
                .Include(p => p.QuotePost).ThenInclude(qp => qp!.PostMedia)
                .Include(p => p.QuotePost).ThenInclude(qp => qp!.LinkPreview)
                .OrderByDescending(p => p.CreatedAt) // Order by Recency first, then score
                .Take(500) // Reduced pool size from 5000 to 500 for massive performance gain
                .ToListAsync();
        }
        catch (Exception ex)
        {
            System.Console.WriteLine($"[PostService] GetDiscoverPostsAsync: Error fetching post pool: {ex.Message}");
            return await GetTrendingPosts24hAsync(userId, limit, skip);
        }

        // 3. Score and rank posts
        // 3. Score and rank posts in parallel
        var scoredPosts = new System.Collections.Concurrent.ConcurrentBag<(Post Post, float Score)>();
        var random = new Random();

        var scoringTasks = postPool.Select(async post =>
        {
            float score = 0;

            // AI Categorization Score
            var imageUrls = post.PostMedia?.Where(m => m.Type == "image" && !string.IsNullOrEmpty(m.Url))
                                      .Select(m => m.Url!)
                                      .ToList();
            
            var categoryScores = await _categorizationService.ScorePostForDiscoverAsync(post.Content ?? "", imageUrls);
            
            // Boost score heavily based on matches with user interests
            bool matchedInterest = false;
            foreach (var interest in userInterests)
            {
                if (categoryScores.TryGetValue(interest, out var confidence))
                {
                    // Massively boost so it always outranks non-interest trending posts
                    score += confidence * 1000.0f; 
                    matchedInterest = true;
                }
            }

            // Engagement Score (scaled)
            score += ((post.LikesCount ?? 0) * 1.0f) + ((post.RepostsCount ?? 0) * 2.0f);

            // Recency Score (decay)
            var hoursOld = (DateTime.UtcNow - (post.CreatedAt ?? DateTime.UtcNow)).TotalHours;
            var recencyFactor = (float)Math.Exp(-hoursOld / 168.0); // 7 days half-life for Discover
            score *= recencyFactor;

            // Add a small random factor to provide variety
            var varietyBoost = (float)random.NextDouble() * 10.0f; 
            score += varietyBoost;

            // Include either interest matches, or highly engaging trending posts, or fresh posts
            if (matchedInterest || score > 1.0f || hoursOld < 168.0)
            {
                scoredPosts.Add((post, score));
            }
        });

        await Task.WhenAll(scoringTasks);

        // 4. Return top ranked posts
        var result = scoredPosts
            .OrderByDescending(x => x.Score)
            .Skip(skip)
            .Take(limit)
            .Select(x => MapToDto(x.Post))
            .ToList();

        var token = userId != Guid.Empty ? await _userService.GetOrRefreshBlueskyTokenAsync(userId) : null;
        var enriched = await EnrichAndFilterPostsAsync(result, userId, token);
        return enriched;
    }

    public async Task<PostDto?> UpdateInteractionSettingsAsync(Guid userId, Guid postId, UpdateInteractionSettingsRequest request)
    {
        var post = await _unitOfWork.Posts.Query()
            .Include(p => p.Author)
            .Include(p => p.PostMedia)
            .Include(p => p.LinkPreview)
            .FirstOrDefaultAsync(p => p.Id == postId);

        if (post == null || post.AuthorId != userId) return null;

        if (request.ReplyRestriction != null)
        {
            post.ReplyRestriction = request.ReplyRestriction;
        }

        if (request.AllowQuotes != null)
        {
            post.AllowQuotes = request.AllowQuotes.Value;
        }

        _unitOfWork.Posts.Update(post);
        await _unitOfWork.CompleteAsync();

        // --- Synchronize Interaction Settings to ATProto ---
        try
        {
            if (post.Author != null && !string.IsNullOrEmpty(post.Author.Did) && !string.IsNullOrEmpty(post.Uri))
            {
                var token = await _distributedCache.GetStringAsync($"BlueskyToken_{userId}");
                if (!string.IsNullOrEmpty(token))
                {
                    if (request.ReplyRestriction != null)
                    {
                        var threadgateRules = new List<object>();
                        if (request.ReplyRestriction == "mentioned") threadgateRules.Add(new Dictionary<string, object> { { "$type", "app.bsky.feed.threadgate#mentionRule" } });
                        else if (request.ReplyRestriction == "followed" || request.ReplyRestriction == "following") threadgateRules.Add(new Dictionary<string, object> { { "$type", "app.bsky.feed.threadgate#followingRule" } });

                        if (request.ReplyRestriction != "anyone" && request.ReplyRestriction != "anybody" && !string.IsNullOrEmpty(request.ReplyRestriction))
                        {
                            var threadgateRecord = new Dictionary<string, object>
                            {
                                { "$type", "app.bsky.feed.threadgate" },
                                { "post", post.Uri },
                                { "createdAt", DateTime.UtcNow.ToString("O") },
                                { "allow", threadgateRules }
                            };

                            await _xrpcProxy.ProxyRequestAsync(
                                post.Author.Did,
                                "com.atproto.repo.putRecord",
                                new Dictionary<string, string?>(),
                                token,
                                "POST",
                                new { repo = post.Author.Did, collection = "app.bsky.feed.threadgate", rkey = post.Tid, record = threadgateRecord },
                                userId
                            );
                        }
                        else
                        {
                            await _xrpcProxy.ProxyRequestAsync(
                                post.Author.Did,
                                "com.atproto.repo.deleteRecord",
                                new Dictionary<string, string?>(),
                                token,
                                "POST",
                                new { repo = post.Author.Did, collection = "app.bsky.feed.threadgate", rkey = post.Tid },
                                userId
                            );
                        }
                    }

                    if (request.AllowQuotes != null)
                    {
                        if (!request.AllowQuotes.Value)
                        {
                            var postgateRecord = new Dictionary<string, object>
                            {
                                { "$type", "app.bsky.feed.postgate" },
                                { "post", post.Uri },
                                { "createdAt", DateTime.UtcNow.ToString("O") },
                                { "embeddingRules", new List<object> { new Dictionary<string, object> { { "$type", "app.bsky.feed.postgate#disableRule" } } } }
                            };

                            await _xrpcProxy.ProxyRequestAsync(
                                post.Author.Did,
                                "com.atproto.repo.putRecord",
                                new Dictionary<string, string?>(),
                                token,
                                "POST",
                                new { repo = post.Author.Did, collection = "app.bsky.feed.postgate", rkey = post.Tid, record = postgateRecord },
                                userId
                            );
                        }
                        else
                        {
                            await _xrpcProxy.ProxyRequestAsync(
                                post.Author.Did,
                                "com.atproto.repo.deleteRecord",
                                new Dictionary<string, string?>(),
                                token,
                                "POST",
                                new { repo = post.Author.Did, collection = "app.bsky.feed.postgate", rkey = post.Tid },
                                userId
                            );
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[UpdateInteractionSettingsAsync] Failed to sync settings to ATProto");
        }

        var dto = MapToDto(post);
        var enriched = await EnrichAndFilterPostsAsync(new List<PostDto> { dto }, userId, null);
        return enriched.FirstOrDefault();
    }

    private async Task<List<Dictionary<string, object>>> GetFacetsAsync(string text)
    {
        var facets = new List<Dictionary<string, object>>();
        var utf8Bytes = System.Text.Encoding.UTF8.GetBytes(text);

        // 1. Mentions (@handle)
        var mentionMatches = System.Text.RegularExpressions.Regex.Matches(text, @"(?:^|\s)@([a-zA-Z0-9.-]+)");
        foreach (System.Text.RegularExpressions.Match match in mentionMatches)
        {
            var handle = match.Groups[1].Value;
            var user = await _unitOfWork.Users.GetByHandleAsync($"{handle}.bsky.social") ?? await _unitOfWork.Users.GetByHandleAsync(handle);
            
            if (user != null && !string.IsNullOrEmpty(user.Did))
            {
                int charStart = match.Groups[1].Index - 1; // Include the '@'
                int charEnd = match.Groups[1].Index + match.Groups[1].Length;
                int byteStart = System.Text.Encoding.UTF8.GetByteCount(text.Substring(0, charStart));
                int byteEnd = byteStart + System.Text.Encoding.UTF8.GetByteCount(text.Substring(charStart, charEnd - charStart));

                facets.Add(new Dictionary<string, object>
                {
                    { "index", new Dictionary<string, object> { { "byteStart", byteStart }, { "byteEnd", byteEnd } } },
                    { "features", new List<Dictionary<string, object>> { new Dictionary<string, object> { { "$type", "app.bsky.richtext.facet#mention" }, { "did", user.Did } } } }
                });
            }
        }

        // 2. Links (http/https)
        var linkMatches = System.Text.RegularExpressions.Regex.Matches(text, @"(?:^|\s)(https?://[^\s]+)");
        foreach (System.Text.RegularExpressions.Match match in linkMatches)
        {
            var url = match.Groups[1].Value;
            int charStart = match.Groups[1].Index;
            int charEnd = charStart + match.Groups[1].Length;
            int byteStart = System.Text.Encoding.UTF8.GetByteCount(text.Substring(0, charStart));
            int byteEnd = byteStart + System.Text.Encoding.UTF8.GetByteCount(text.Substring(charStart, charEnd - charStart));

            facets.Add(new Dictionary<string, object>
            {
                { "index", new Dictionary<string, object> { { "byteStart", byteStart }, { "byteEnd", byteEnd } } },
                { "features", new List<Dictionary<string, object>> { new Dictionary<string, object> { { "$type", "app.bsky.richtext.facet#link" }, { "uri", url } } } }
            });
        }

        return facets.OrderBy(f => ((Dictionary<string, object>)f["index"])["byteStart"]).ToList();
    }

    /// <summary>
    /// Called by FirehoseService when a remote Like/Repost of a local post is detected.
    /// Only updates the count if the subject AT URI belongs to a local post (i.e., the post is in our DB).
    /// Fire-and-forget safe: all exceptions are swallowed.
    /// </summary>
    public async Task IncrementRemoteInteractionAsync(string? subjectUri, string type, int delta,
        string? actorDid = null, string? recordPath = null)
    {
        try
        {
            if (string.IsNullOrEmpty(subjectUri)) return;

            // Only process URIs that reference local posts.
            // Local posts have URIs like: at://<localDid>/app.bsky.feed.post/<tid>
            
            // Optimization: Extract TID from URI if possible
            string? tid = null;
            if (subjectUri.Contains("/app.bsky.feed.post/"))
            {
                tid = subjectUri.Split('/').LastOrDefault();
            }

            var post = await _unitOfWork.Posts.Query()
                .FirstOrDefaultAsync(p => p.Uri == subjectUri || (tid != null && p.Tid == tid));

            if (post == null)
            {
                _logger.LogTrace("[Firehose] IncrementRemoteInteraction: No local post for URI {Uri}", subjectUri);
                return;
            }

            if (type == "like")
            {
                post.LikesCount = Math.Max(0, (post.LikesCount ?? 0) + delta);
            }
            else if (type == "repost")
            {
                post.RepostsCount = Math.Max(0, (post.RepostsCount ?? 0) + delta);
            }

            _unitOfWork.Posts.Update(post);
            await _unitOfWork.CompleteAsync();

            _logger.LogInformation("[Firehose] Incremented {Type} by {Delta} for local post {PostId}", type, delta, post.Id);

            // [NEW] Trigger notification for Likes/Reposts on local posts
            if (delta > 0 && !string.IsNullOrEmpty(actorDid))
            {
                var sender = await _unitOfWork.Users.Query().FirstOrDefaultAsync(u => u.Did == actorDid);
                if (sender != null)
                {
                    var recipient = await _unitOfWork.Users.GetByIdAsync(post.AuthorId);
                    if (recipient != null && recipient.Id != sender.Id) // Don't notify self-interactions
                    {
                        var notification = new Notification
                        {
                            Id = Guid.NewGuid(),
                            Tid = ProtocolUtils.GenerateTid(),
                            Type = type, // "like" or "repost"
                            SenderId = sender.Id,
                            RecipientId = recipient.Id,
                            PostId = post.Id,
                            IsRead = false,
                            CreatedAt = DateTime.UtcNow
                        };
                        await _notificationService.CreateNotificationAsync(notification);
                    }
                }
            }

            // Broadcast the updated counts to spectators of this post via SignalR
            await _postHubContext.Clients.Group($"post-{post.Id}").SendAsync("UpdatePostStats", new
            {
                postId = post.Id,
                uri = post.Uri,
                likesCount = post.LikesCount,
                repostsCount = post.RepostsCount,
                bookmarksCount = post.BookmarksCount,
                repliesCount = post.RepliesCount,
                quotesCount = post.QuotesCount,
                timestamp = DateTime.UtcNow
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Firehose] IncrementRemoteInteractionAsync failed for URI {Uri}", subjectUri);
        }
    }

    private async Task<string?> GenerateThumbnailAsync(string fullPath)
    {
        try
        {
            var fileName = Path.GetFileName(fullPath);
            var folder = Path.GetFileName(Path.GetDirectoryName(fullPath));
            
            var thumbDirectory = Path.Combine(_environment.WebRootPath ?? "wwwroot", "uploads", "thumbnails", folder ?? "");
            if (!Directory.Exists(thumbDirectory)) Directory.CreateDirectory(thumbDirectory);

            var thumbPath = Path.Combine(thumbDirectory, fileName);

            if (!File.Exists(thumbPath))
            {
                using (var image = await Image.LoadAsync(fullPath))
                {
                    image.Mutate(x => x.Resize(new ResizeOptions
                    {
                        Size = new Size(400, 400),
                        Mode = ResizeMode.Max
                    }));
                    await image.SaveAsync(thumbPath);
                }
            }

            return $"/uploads/thumbnails/{folder}/{fileName}";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error generating thumbnail for {FullPath}", fullPath);
            return null;
        }
    }

    private bool TryExtractReplyUris(JsonElement record, out string? parentUri, out string? rootUri)
    {
        parentUri = null;
        rootUri = null;

        if (!record.TryGetProperty("reply", out var replyElement))
        {
            return false;
        }

        if (replyElement.TryGetProperty("parent", out var parentElement) &&
            parentElement.TryGetProperty("uri", out var parentUriElement))
        {
            parentUri = parentUriElement.GetString();
        }

        if (replyElement.TryGetProperty("root", out var rootElement) &&
            rootElement.TryGetProperty("uri", out var rootUriElement))
        {
            rootUri = rootUriElement.GetString();
        }

        return !string.IsNullOrWhiteSpace(parentUri);
    }

    private bool TryExtractReplyUris(Dictionary<string, object> record, out string? parentUri, out string? rootUri)
    {
        parentUri = null;
        rootUri = null;

        if (!record.TryGetValue("reply", out var replyObj) || replyObj is not Dictionary<string, object> replyDict)
        {
            return false;
        }

        if (replyDict.TryGetValue("parent", out var parentObj) && parentObj is Dictionary<string, object> parentDict)
        {
            parentUri = TryGetUriValue(parentDict);
        }

        if (replyDict.TryGetValue("root", out var rootObj) && rootObj is Dictionary<string, object> rootDict)
        {
            rootUri = TryGetUriValue(rootDict);
        }

        return !string.IsNullOrWhiteSpace(parentUri);
    }

    private static string? TryGetUriValue(Dictionary<string, object> node)
    {
        if (node.TryGetValue("uri", out var uriValue))
        {
            return uriValue?.ToString();
        }

        return null;
    }

    private async Task<Post?> FindOrCreateRemotePostStubAsync(string? atUri, bool autoSave = true, Dictionary<string, Guid>? uriGuidMap = null)
    {
        if (string.IsNullOrWhiteSpace(atUri))
        {
            return null;
        }

        // Check the memory map first (for uncommitted records in this batch)
        if (uriGuidMap != null && uriGuidMap.TryGetValue(atUri, out var mappedId))
        {
            return new Post { Id = mappedId, Uri = atUri }; // Stub object with correct ID
        }

        // 1. Try finding by URI first (fastest)
        var existingPost = await _unitOfWork.Posts.Query()
            .FirstOrDefaultAsync(p => p.Uri == atUri);
        if (existingPost != null)
        {
            return existingPost;
        }

        // 2. Parse URI to get DID and TID (rkey)
        var segments = atUri.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 4)
        {
            return null;
        }

        var did = segments[1];
        var tid = segments[^1];

        // 3. Find/Create Author record first (DID is canonical)
        var author = await _unitOfWork.Users.Query()
            .FirstOrDefaultAsync(u => u.Did == did);
        if (author == null)
        {
            author = new User
            {
                Id = Guid.NewGuid(),
                Did = did,
                Handle = did,
                Username = did.Length > 20 ? did.Substring(0, 20) : did,
                Email = $"{did}@placeholder.com",
                PasswordHash = "remote",
                Salt = "remote",
                IsVerified = true,
                CreatedAt = DateTime.UtcNow
            };
            await _unitOfWork.Users.AddAsync(author);
            if (autoSave) await _unitOfWork.CompleteAsync();
        }

        // 4. CANONICAL LOOKUP: Try finding by AuthorId + Tid
        // This is key to preventing duplicates for handle-based vs DID-based URIs
        existingPost = await _unitOfWork.Posts.Query()
            .FirstOrDefaultAsync(p => p.AuthorId == author.Id && p.Tid == tid);
            
        if (existingPost != null)
        {
            // Update the URI if it changed (e.g. from handle to DID)
            if (existingPost.Uri != atUri) {
                existingPost.Uri = atUri;
                _unitOfWork.Posts.Update(existingPost);
            }
            return existingPost;
        }

        var stubPost = new Post
        {
            Id = Guid.NewGuid(),
            AuthorId = author.Id,
            Tid = tid,
            Uri = atUri,
            Content = string.Empty,
            CreatedAt = DateTime.UtcNow,
            IsDeleted = false
        };

        await _unitOfWork.Posts.AddAsync(stubPost);
        if (uriGuidMap != null) uriGuidMap[atUri] = stubPost.Id;
        if (autoSave) await _unitOfWork.CompleteAsync();
        return stubPost;
    }

    public async Task IngestThreadRecursiveAsync(Newtonsoft.Json.Linq.JToken? node)
    {
        if (node == null) return;

        try 
        {
            var uriGuidMap = new Dictionary<string, Guid>();
            await IngestThreadRecursiveInternalAsync(node, uriGuidMap);
            await _unitOfWork.CompleteAsync(); // Save everything in one big batch
            _logger.LogInformation("[PostService] IngestThreadRecursiveAsync: Successfully ingested {Count} posts in batch.", uriGuidMap.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[PostService] IngestThreadRecursiveAsync failed");
        }
    }

    private async Task IngestThreadRecursiveInternalAsync(Newtonsoft.Json.Linq.JToken? node, Dictionary<string, Guid> uriGuidMap)
    {
        if (node == null) return;

        // 1. Ingest the current post
        var postNode = node["post"];
        if (postNode != null)
        {
            await IngestPostNodeAsync(postNode, autoSave: false, uriGuidMap: uriGuidMap);
        }

        // 2. Recursively ingest parent
        var parentNode = node["parent"];
        if (parentNode != null && parentNode["post"] != null)
        {
            await IngestThreadRecursiveInternalAsync(parentNode, uriGuidMap);
        }

        // 3. Recursively ingest replies
        var replies = node["replies"];
        if (replies != null && replies.Type == Newtonsoft.Json.Linq.JTokenType.Array)
        {
            foreach (var reply in replies)
            {
                await IngestThreadRecursiveInternalAsync(reply, uriGuidMap);
            }
        }
    }

    public async Task<Guid?> IngestPostNodeAsync(Newtonsoft.Json.Linq.JToken? postNode, bool autoSave = true, Dictionary<string, Guid>? uriGuidMap = null)
    {
        if (postNode == null) return null;

        var uri = postNode["uri"]?.ToString();
        var cid = postNode["cid"]?.ToString();
        if (string.IsNullOrEmpty(uri)) return null;

        // Check the memory map first (for uncommitted records in this batch)
        if (uriGuidMap != null && uriGuidMap.TryGetValue(uri, out var mappedId))
        {
            return mappedId;
        }

        var authorNode = postNode["author"];
        if (authorNode == null) return null;

        var did = authorNode["did"]?.ToString();
        if (string.IsNullOrEmpty(did)) return null;

        // Use change tracker + DB to avoid duplicates within same transaction
        var tid = uri.Split('/').Last();
        var existing = await _unitOfWork.Posts.Query()
            .Include(p => p.Author)
            .FirstOrDefaultAsync(p => p.Uri == uri || p.Cid == cid || (p.Tid == tid && p.Author != null && p.Author.Did == did));
            
        if (existing != null) {
            // Update the URI/CID if they were different (e.g. handle vs DID)
            if (existing.Uri != uri || (cid != null && existing.Cid != cid)) {
                existing.Uri = uri;
                if (cid != null) existing.Cid = cid;
                _unitOfWork.Posts.Update(existing);
            }
            if (!string.IsNullOrEmpty(existing.Content)) return existing.Id;
        }

        var author = await _unitOfWork.Users.Query().FirstOrDefaultAsync(u => u.Did == did);
        if (author == null)
        {
            var stubHandle = authorNode["handle"]?.ToString() ?? did;
            author = new User
            {
                Id = Guid.NewGuid(),
                Did = did,
                Handle = stubHandle,
                Username = stubHandle.Contains('.') ? stubHandle.Split('.').First() : (stubHandle.Length > 20 ? stubHandle.Substring(0, 20) : stubHandle),
                DisplayName = authorNode["displayName"]?.ToString(),
                AvatarUrl = authorNode["avatar"]?.ToString(),
                IsVerified = true,
                CreatedAt = DateTime.UtcNow
            };
            await _unitOfWork.Users.AddAsync(author);
            if (autoSave) await _unitOfWork.CompleteAsync();
        }

        var recordNode = postNode["record"];
        if (recordNode == null) return null;

        Guid? replyToPostId = null;
        Guid? rootPostId = null;
        Post parentPost = null;
        Post rootPost = null;

        if (recordNode["reply"] != null)
        {
            var parentUri = recordNode["reply"]["parent"]?["uri"]?.ToString();
            var rootUri = recordNode["reply"]["root"]?["uri"]?.ToString();

            if (!string.IsNullOrEmpty(parentUri))
            {
                parentPost = await FindOrCreateRemotePostStubAsync(parentUri, autoSave: false, uriGuidMap: uriGuidMap);
                replyToPostId = parentPost?.Id;
            }

            if (!string.IsNullOrEmpty(rootUri))
            {
                rootPost = await FindOrCreateRemotePostStubAsync(rootUri, autoSave: false, uriGuidMap: uriGuidMap);
                rootPostId = rootPost?.Id;
            }
        }

        var post = existing ?? new Post { Id = Guid.NewGuid() };
        
        // Extract CreatedAt from remote record if available
        if (recordNode["createdAt"] != null && DateTime.TryParse(recordNode["createdAt"].ToString(), out var remoteCreatedAt))
        {
            post.CreatedAt = remoteCreatedAt;
        }
        else if (post.CreatedAt == null)
        {
            post.CreatedAt = DateTime.UtcNow;
        }

        post.AuthorId = author.Id;
        post.Uri = uri;
        post.Cid = cid;
        post.Tid = uri.Split('/').Last();
        post.Content = recordNode["text"]?.ToString() ?? "";
        post.ReplyToPostId = replyToPostId;
        post.ReplyToPost = parentPost; // Populate in-memory for MapToDto
        post.RootPostId = rootPostId;
        post.RootPost = rootPost; // Populate in-memory for MapToDto
        post.LikesCount = postNode["likeCount"]?.ToObject<int>() ?? 0;
        post.RepostsCount = postNode["repostCount"]?.ToObject<int>() ?? 0;
        post.RepliesCount = postNode["replyCount"]?.ToObject<int>() ?? 0;
        post.IsDeleted = false;

        if (existing == null)
        {
            await _unitOfWork.Posts.AddAsync(post);
        }
        else
        {
            _unitOfWork.Posts.Update(post);
        }

        if (uriGuidMap != null) uriGuidMap[uri] = post.Id;
        if (autoSave) await _unitOfWork.CompleteAsync();

        // Recursively ingest embeds (Images, Video, Links)
        if (postNode["embed"] != null)
        {
            await IngestEmbedsAsync(post, postNode["embed"], autoSave: autoSave);
            if (autoSave) await _unitOfWork.CompleteAsync();
        }

        return post.Id;
    }
    private async Task<byte[]> CompressImageForBlueskyAsync(string fullPath)
    {
        try
        {
            using (var image = await Image.LoadAsync(fullPath))
            {
                const int targetSize = 950000; // 950 KB target
                int maxWidth = 2000;
                
                // First pass: Resize if needed
                if (image.Width > maxWidth)
                {
                    var ratio = (double)maxWidth / image.Width;
                    image.Mutate(x => x.Resize(maxWidth, (int)(image.Height * ratio)));
                }

                using (var ms = new MemoryStream())
                {
                    // Binary search for optimal quality (much faster than linear)
                    int minQuality = 10;
                    int maxQuality = 85;
                    int bestQuality = 85;
                    byte[]? bestResult = null;

                    while (minQuality <= maxQuality)
                    {
                        int midQuality = (minQuality + maxQuality) / 2;
                        ms.SetLength(0);
                        
                        await image.SaveAsJpegAsync(ms, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = midQuality });
                        
                        if (ms.Length <= targetSize)
                        {
                            // This quality works, save it and try higher quality
                            bestQuality = midQuality;
                            bestResult = ms.ToArray();
                            minQuality = midQuality + 1;
                        }
                        else
                        {
                            // Too large, try lower quality
                            maxQuality = midQuality - 1;
                        }
                    }

                    // If even at lowest quality it's still too large, aggressively resize
                    if (bestResult == null || bestResult.Length > targetSize)
                    {
                        maxWidth = 1200; // More aggressive resize
                        image.Mutate(x => x.Resize(maxWidth, (int)(image.Height * ((double)maxWidth / image.Width))));
                        
                        ms.SetLength(0);
                        await image.SaveAsJpegAsync(ms, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 75 });
                        return ms.ToArray();
                    }

                    return bestResult;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[CompressImageForBlueskyAsync] Error compressing {Path}", fullPath);
            return await File.ReadAllBytesAsync(fullPath); // Fallback to original
        }
    }

    private async Task SyncProfileRecordAsync(User user, string? pinnedUri, string? pinnedCid)
    {
        if (string.IsNullOrEmpty(user.Did)) return;

        // 1. Get current profile record
        var profile = await GetCurrentProfileRecordAsync(user);
        if (profile == null)
        {
             profile = new Dictionary<string, object> 
             { 
                 { "$type", "app.bsky.actor.profile" },
                 { "displayName", user.DisplayName ?? "" },
                 { "description", user.Bio ?? "" }
             };
        }

        // 2. Update pinnedPost
        if (pinnedUri != null && pinnedCid != null)
        {
            profile["pinnedPost"] = new { uri = pinnedUri, cid = pinnedCid };
        }
        else
        {
            profile.Remove("pinnedPost");
        }

        // 3. Save
        await SaveProfileRecordAsync(user, profile);
    }

    private async Task<Dictionary<string, object>?> GetCurrentProfileRecordAsync(User user)
    {
        try
        {
            var nsid = "com.atproto.repo.getRecord";
            var query = new Dictionary<string, string?> {
                { "repo", user.Did },
                { "collection", "app.bsky.actor.profile" },
                { "rkey", "self" }
            };

            var response = await _xrpcProxy.ProxyRequestAsync(user.Did!, nsid, query);
            if (response.Success)
            {
                using var doc = JsonDocument.Parse(response.Content);
                if (doc.RootElement.TryGetProperty("value", out var val))
                {
                    return JsonSerializer.Deserialize<Dictionary<string, object>>(val.GetRawText());
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error getting profile record for {Did}", user.Did);
        }
        return null;
    }

    private async Task SaveProfileRecordAsync(User user, Dictionary<string, object> profile)
    {
        if (user.Did!.StartsWith("did:local:"))
        {
            // Local PDS
            await _repoManager.CreateRecordAsync(user.Did, "app.bsky.actor.profile", profile, "self");
        }
        else
        {
            // Remote PDS (BlueSky)
            var token = await _userService.GetOrRefreshBlueskyTokenAsync(user.Id);
            if (string.IsNullOrEmpty(token)) return;

            var nsid = "com.atproto.repo.putRecord";
            var body = new {
                repo = user.Did,
                collection = "app.bsky.actor.profile",
                rkey = "self",
                record = profile
            };

            await _xrpcProxy.ProxyRequestAsync(user.Did!, nsid, new Dictionary<string, string?>(), token, "POST", body, user.Id);
        }
    }

    private User MapBlueskyActor(JsonElement root)
    {
        var did = root.GetProperty("did").GetString() ?? "";
        var profileHandle = root.TryGetProperty("handle", out var hp) ? hp.GetString() : null;
        var deterministicId = CreateDeterministicGuid(did);

        return new User
        {
            Id = deterministicId,
            Did = did,
            Handle = profileHandle,
            Username = profileHandle?.Split('.')[0] ?? did,
            DisplayName = root.TryGetProperty("displayName", out var dn0) ? dn0.GetString() : null,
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
    }

    private Guid CreateDeterministicGuid(string input)
    {
        using (var sha256 = System.Security.Cryptography.SHA256.Create())
        {
            var hash = sha256.ComputeHash(System.Text.Encoding.UTF8.GetBytes(input));
            var guidBytes = new byte[16];
            Array.Copy(hash, guidBytes, 16);
            return new Guid(guidBytes);
        }
    }

    /// <inheritdoc />
    public async Task SendInteractionsAsync(Guid userId, List<InteractionSignal> signals)
    {
        if (signals == null || signals.Count == 0) return;

        // Only forward signals for real AT-URIs (skip local-only posts)
        var validSignals = signals
            .Where(s => !string.IsNullOrEmpty(s.Item) && s.Item.StartsWith("at://"))
            .Take(50) // AT Proto spec recommends ≤50 per batch
            .ToList();

        if (validSignals.Count == 0) return;

        // Run completely fire-and-forget — never let this block the caller
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var userService = scope.ServiceProvider.GetRequiredService<IUserService>();
                var xrpcProxy = scope.ServiceProvider.GetRequiredService<IXrpcProxyService>();
                var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

                var user = await unitOfWork.Users.GetByIdAsync(userId);
                if (user == null || string.IsNullOrEmpty(user.Did)) return;

                var token = await userService.GetOrRefreshBlueskyTokenAsync(userId);
                if (string.IsNullOrEmpty(token)) return;

                // Build the payload matching app.bsky.feed.sendInteractions lexicon
                var body = new
                {
                    interactions = validSignals.Select(s => new
                    {
                        item = s.Item,
                        @event = s.Event,
                        feedContext = s.FeedContext
                    }).ToArray()
                };

                var result = await xrpcProxy.ProxyRequestAsync(
                    user.Did,
                    "app.bsky.feed.sendInteractions",
                    new Dictionary<string, string?>(),
                    token,
                    "POST",
                    body,
                    userId
                );

                if (!result.Success)
                {
                    _logger.LogDebug("[SendInteractionsAsync] PDS returned {Status}: {Content}", result.StatusCode, result.Content);
                }
                else
                {
                    _logger.LogDebug("[SendInteractionsAsync] Sent {Count} interaction signals for user {UserId}", validSignals.Count, userId);
                }
            }
            catch (Exception ex)
            {
                // Silently swallow — this is a best-effort telemetry call
                _logger.LogDebug(ex, "[SendInteractionsAsync] Non-critical failure sending interaction signals for user {UserId}", userId);
            }
        });
    }

    private async Task<(string? Did, bool Enabled)> GetViewerViewCountMetaAsync(Guid viewerId)
    {
        var row = await _unitOfWork.Users.Query()
            .AsNoTracking()
            .Where(u => u.Id == viewerId)
            .Select(u => new
            {
                u.Did,
                Enabled = u.UserSetting != null ? u.UserSetting.EnablePostViewCounts : null
            })
            .FirstOrDefaultAsync();
        return (row?.Did, row?.Enabled ?? true);
    }

    private async Task ApplyThreadViewCountsAsync(
        List<Newtonsoft.Json.Linq.JToken> postNodes,
        string? viewerDid,
        bool viewerViewCountsEnabled,
        Dictionary<string, int>? localViewByUri)
    {
        static int ParseViewIntToken(Newtonsoft.Json.Linq.JToken? t) =>
            t != null && int.TryParse(t.ToString(), out int v) ? v : 0;

        var ownNodes = new List<(Newtonsoft.Json.Linq.JObject Obj, string UriLower, int RemoteViews, int LocalViews)>();
        var urisNeedingShadowLookup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in postNodes)
        {
            if (node is not Newtonsoft.Json.Linq.JObject nodeObj) continue;
            var authorDid = nodeObj["author"]?["did"]?.ToString();
            bool isOwn = !string.IsNullOrEmpty(viewerDid) &&
                         !string.IsNullOrEmpty(authorDid) &&
                         string.Equals(viewerDid, authorDid, StringComparison.OrdinalIgnoreCase);

            if (!isOwn || !viewerViewCountsEnabled)
            {
                nodeObj.Remove("viewCount");
                continue;
            }

            var nodeUriLower = nodeObj["uri"]?.ToString()?.ToLowerInvariant() ?? string.Empty;
            int remoteViews = ParseViewIntToken(nodeObj["viewCount"]);
            int localViews = 0;
            if (localViewByUri != null && !string.IsNullOrEmpty(nodeUriLower) && localViewByUri.TryGetValue(nodeUriLower, out var lv))
            {
                localViews = lv;
            }
            if (localViews == 0 && !string.IsNullOrEmpty(nodeUriLower))
            {
                urisNeedingShadowLookup.Add(nodeUriLower);
            }
            ownNodes.Add((nodeObj, nodeUriLower, remoteViews, localViews));
        }

        if (ownNodes.Count == 0) return;

        var shadowCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (urisNeedingShadowLookup.Count > 0)
        {
            var tasks = urisNeedingShadowLookup.Select(async u => (Uri: u, Count: await GetShadowViewCountAsync(u)));
            foreach (var result in await Task.WhenAll(tasks))
            {
                shadowCounts[result.Uri] = result.Count;
            }
        }

        foreach (var (obj, uriLower, remoteViews, localViews) in ownNodes)
        {
            int shadowViews = localViews == 0 && shadowCounts.TryGetValue(uriLower, out var sv) ? sv : 0;
            obj["viewCount"] = Math.Max(remoteViews, localViews > 0 ? localViews : shadowViews);
        }
    }

    private async Task<int> GetShadowViewCountAsync(string normalizedUri)
    {
        try
        {
            var raw = await _distributedCache.GetStringAsync($"LocalPostViewCount_{normalizedUri}");
            return int.TryParse(raw, out var count) ? count : 0;
        }
        catch
        {
            return 0;
        }
    }

    public async Task TrackPostViewAsync(string viewerKey, Guid? viewerId, string? postId, string? uri, CancellationToken ct = default)
    {
        var normalizedKey = !string.IsNullOrWhiteSpace(uri)
            ? uri.Trim().ToLowerInvariant()
            : postId?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normalizedKey)) return;

        // 15-minute deduplication window per (viewerKey, post)
        try
        {
            var dedupHash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"{viewerKey}|{normalizedKey}")));
            var dedupCacheKey = $"PostViewSeen_{dedupHash}";
            var alreadySeen = await _distributedCache.GetStringAsync(dedupCacheKey, ct);
            if (!string.IsNullOrEmpty(alreadySeen)) return;

            await _distributedCache.SetStringAsync(
                dedupCacheKey,
                "1",
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15) },
                ct);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[TrackPostViewAsync] Redis dedup unavailable for {Key}", normalizedKey);
        }

        // Increment SQL ViewCount if a local Post record exists
        try
        {
            Guid? parsedGuid = Guid.TryParse(postId, out var g) ? g : null;
            string? rkey = !string.IsNullOrWhiteSpace(uri) ? uri.Trim().Split('/').LastOrDefault() : null;
            if (string.IsNullOrEmpty(rkey) && !string.IsNullOrWhiteSpace(postId) && parsedGuid == null && postId.Length <= 20)
            {
                rkey = postId.Trim();
            }

            var updatedRows = 0;
            if (parsedGuid.HasValue)
            {
                updatedRows = await _unitOfWork.Posts.Query()
                    .Where(p => p.Id == parsedGuid.Value)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.ViewCount, p => p.ViewCount + 1), ct);
            }
            else if (!string.IsNullOrEmpty(rkey) && rkey.Length <= 20)
            {
                updatedRows = await _unitOfWork.Posts.Query()
                    .Where(p => p.Tid == rkey)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.ViewCount, p => p.ViewCount + 1), ct);
            }
            else if (!string.IsNullOrWhiteSpace(uri))
            {
                var uriVal = uri.Trim();
                updatedRows = await _unitOfWork.Posts.Query()
                    .Where(p => p.Uri == uriVal)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.ViewCount, p => p.ViewCount + 1), ct);
            }

            // Fallback shadow counter for remote posts not yet ingested into SQL
            if (updatedRows == 0 && !string.IsNullOrWhiteSpace(uri))
            {
                var shadowKey = $"LocalPostViewCount_{uri.Trim().ToLowerInvariant()}";
                var current = await GetShadowViewCountAsync(uri.Trim().ToLowerInvariant());
                await _distributedCache.SetStringAsync(
                    shadowKey,
                    (current + 1).ToString(),
                    new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(30) },
                    ct);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[TrackPostViewAsync] Failed to increment view count for {Key}", normalizedKey);
        }
    }
}

