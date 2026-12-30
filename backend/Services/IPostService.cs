using BSkyClone.DTOs;
using BSkyClone.Models;

namespace BSkyClone.Services;

public interface IPostService
{
    Task<PagedPostDto> GetTimelineAsync(Guid userId, int skip = 0, int take = 30, string? cursor = null, bool bypassCache = false, bool skipDeepResolution = false, System.Threading.CancellationToken ct = default);
    IAsyncEnumerable<PostDto> GetTimelineStreamAsync(Guid userId, int skip = 0, int take = 30, string? cursor = null, bool bypassCache = false, bool skipDeepResolution = false, System.Threading.CancellationToken ct = default);
    Task<PagedPostDto> GetUserPostsAsync(string handleOrDid, Guid? viewerId, int skip = 0, int take = 30, string? type = null, string? cursor = null, bool bypassCache = false, bool includePins = false);
    IAsyncEnumerable<PostDto> GetUserPostsStreamAsync(string handleOrDid, Guid? viewerId, int limit = 30, string? type = null, string? cursor = null, bool includePins = false);
    Task<PostDto> CreatePostAsync(Guid userId, CreatePostRequest request);
    Task<PostDto?> UpdatePostAsync(Guid userId, Guid postId, CreatePostRequest request);
    Task<List<PostVersionDto>> GetPostVersionsAsync(string? uri, Guid? postId, Guid? viewerId);

    Task<PostDto?> GetPostByIdAsync(Guid postId, Guid? viewerId = null, bool bypassCache = false);
    Task<IEnumerable<PostDto>> GetPostsByIdsAsync(IEnumerable<Guid> postIds, Guid? viewerId = null);
    Task<PostDto?> GetPostByTidAsync(string tid, Guid? viewerId = null, bool bypassCache = false);
    Task<List<PostDto>> GetPostsByTidsAsync(List<string> tids, Guid? viewerId = null);
    Task<PostDto?> GetPostByUriAsync(string uri, Guid? viewerId = null, bool bypassCache = false);
    Task FetchRemoteAuthorFeedAsync(string did, string? type = null, string? cursor = null);
    Task ProcessRemotePostAsync(string did, string path, string cid, byte[] recordData);
    Task<List<Guid>> DeletePostAsync(Guid userId, Guid postId);
    Task<object> ToggleLikeAsync(Guid userId, Guid postId, bool? clientIsLiked = null, string? clientLikeUri = null, string? fallbackUri = null, string? clientCid = null);
    Task<object> ToggleBookmarkAsync(Guid userId, Guid postId, string? uri = null);
    Task<object> ToggleRepostAsync(Guid userId, Guid postId, bool? clientIsReposted = null, string? clientRepostUri = null, string? fallbackUri = null);
    Task<IEnumerable<PostDto>> GetPostRepliesAsync(Guid postId, Guid? viewerId = null, int skip = 0, int take = 20);
    Task<IEnumerable<PostDto>> GetTrendingPostsAsync(Guid? viewerId = null, int skip = 0, int take = 30, List<string>? userInterests = null, bool bypassCache = false, bool skipDeepResolution = false, System.Threading.CancellationToken ct = default);
    Task<IEnumerable<PostDto>> GetTrendingPosts24hAsync(Guid? viewerId = null, int limit = 50, int skip = 0, bool bypassCache = false, bool skipDeepResolution = false, System.Threading.CancellationToken ct = default);
    Task<IEnumerable<PostDto>> GetGuestDiscoverPostsAsync(int take = 20, int skip = 0);
    Task<PagedPostDto> GetBookmarkedPostsAsync(Guid userId, int skip = 0, int take = 20);

    Task<IEnumerable<PostDto>> GetPostsByTagAsync(string tag, Guid? viewerId = null, int limit = 20, int offset = 0, System.Threading.CancellationToken ct = default);
    Task<IEnumerable<PostDto>> GetDiscoverPostsAsync(Guid userId, int limit = 50, int skip = 0, bool bypassCache = false);
    Task<IEnumerable<PostDto>> SearchPostsDBAsync(string query, Guid? viewerId = null, int limit = 20, int offset = 0);
    Task<IEnumerable<PostDto>> SearchPostsRemoteAsync(string query, string? token, int skip = 0, int take = 20, string? author = null, string? since = null, string? until = null, string? lang = null, string? domain = null, string? sort = null, bool? hasImages = null, bool? hasVideo = null, bool? hasLinks = null, System.Threading.CancellationToken ct = default);
    Task<IEnumerable<PostInteractionStatusDto>> GetInteractionStatusesAsync(Guid userId, IEnumerable<string> uris);
    Task<IEnumerable<PostInteractionStatusDto>> GetViewerStateFromAppViewAsync(Guid userId, IEnumerable<string> uris);
    Task<PostDto?> UpdateInteractionSettingsAsync(Guid userId, Guid postId, UpdateInteractionSettingsRequest request);
    Task<object?> GetPostThreadAsync(string uri, int depth, int parentHeight, Guid? viewerId = null, int take = 20);
    Task<object?> GetPostThreadV2Async(string anchor, int below, int parentHeight, string sort = "top", Guid? viewerId = null);
    Task PinPostAsync(Guid userId, string postUri);
    Task UnpinPostAsync(Guid userId);
    PostDto MapToDto(Post post);
    List<PostDto> MapBlueskyFeed(System.Text.Json.JsonElement feedArray);
    PostDto? MapBlueskyPost(System.Text.Json.JsonElement postObj);
    Task<List<PostDto>> EnrichAndFilterPostsAsync(List<PostDto> posts, Guid viewerId, string? token = null, bool isTimeline = false, bool forceDropHidden = true, bool bypassRemoteCache = false, bool skipDeepResolution = false, System.Threading.CancellationToken ct = default);
    Task<(string path, string cid, string? thumbnail)> SaveBlobAsync(Stream stream, string contentType, string folder);
    public string GenerateTid();
    /// <summary>
    /// Called by FirehoseService when a remote Like/Repost targeting a local post is detected.
    /// Increments (or decrements) the appropriate count directly on the local post row.
    /// </summary>
    Task IncrementRemoteInteractionAsync(string? subjectUri, string type, int delta, string? actorDid = null, string? recordPath = null);
    Task IngestThreadRecursiveAsync(Newtonsoft.Json.Linq.JToken? node);
    /// <summary>
    /// Fire-and-forget: proxy interaction signals (seen, liked, reposted, etc.) to app.bsky.feed.sendInteractions on the user's PDS.
    /// </summary>
    Task SendInteractionsAsync(Guid userId, List<InteractionSignal> signals);
    /// <summary>
    /// Records a deduplicated post view (15-minute window per viewer+post) for author-only private view counts.
    /// </summary>
    Task TrackPostViewAsync(string viewerKey, Guid? viewerId, string? postId, string? uri, CancellationToken ct = default);
}

