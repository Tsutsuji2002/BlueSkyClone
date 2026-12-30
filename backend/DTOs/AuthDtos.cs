using System;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using BSkyClone.Services;

namespace BSkyClone.DTOs;

public record RegisterRequest(
    string Email,
    string Password,
    string Username,
    DateTime DateOfBirth,
    string? DisplayName,
    string HostingProvider = "bsky.social",
    string? VerificationPhone = null,
    string? VerificationCode = null
);

public record PhoneVerificationRequest(
    string PhoneNumber
);

public record LoginRequest(
    [Required, StringLength(256)] string Identifier, // Email or Handle
    [Required, StringLength(128)] string Password,
    bool RememberMe = false
);

public record SwitchRequest(
    [Required] string RefreshToken
);

public record ProfileLinkDto(
    string Url,
    string? Title = null,
    string? IconUrl = null,
    string? Uri = null,
    string? Cid = null
);

public record ActorStatusDto(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("isActive")] bool IsActive,
    [property: JsonPropertyName("expiresAt")] string? ExpiresAt = null,
    [property: JsonPropertyName("uri")] string? Uri = null,
    [property: JsonPropertyName("title")] string? Title = null,
    [property: JsonPropertyName("description")] string? Description = null,
    [property: JsonPropertyName("thumb")] string? Thumb = null,
    [property: JsonPropertyName("durationMinutes")] int? DurationMinutes = null,
    [property: JsonPropertyName("createdAt")] string? CreatedAt = null
);

public record SetLiveStatusRequest(
    string Url,
    int DurationMinutes = 60,
    string? Title = null,
    string? Description = null
);

public record UserDto(
    Guid Id,
    string Username,
    string Handle,
    string Email,
    string? DisplayName,
    [property: JsonPropertyName("avatar")] string? AvatarUrl,
    [property: JsonPropertyName("coverImage")] string? CoverImageUrl,
    string? Bio,
    string? Location,
    string? Website,
    DateTime? DateOfBirth,
    int? FollowersCount,
    int? FollowingCount,
    int? PostsCount,
    string Role = "user",
    int? ListMembershipStatus = null,
    bool IsVerified = false,
    string? Did = null,
    string? FollowingReference = null,
    bool EmailConfirmed = true
)
{
    [JsonPropertyName("isFollowing")]
    public bool? IsFollowing { get; init; }
    
    [JsonPropertyName("isBlockedBy")]
    public bool? IsBlockedBy { get; init; }
    
    [JsonPropertyName("isBlocking")]
    public bool? IsBlocking { get; init; }
    
    [JsonPropertyName("blockingReference")]
    public string? BlockingReference { get; init; }
    
    [JsonPropertyName("isMuted")]
    public bool? IsMuted { get; init; }
    
    [JsonPropertyName("isRepostsHidden")]
    public bool? IsRepostsHidden { get; init; }
    
    [JsonPropertyName("isFollowedBy")]
    public bool? IsFollowedBy { get; init; }

    [JsonPropertyName("mutedBy")]
    public MutedByListDto? MutedBy { get; init; }

    [JsonPropertyName("muteInfo")]
    public PostMuteDto? MuteInfo { get; set; }

    [JsonPropertyName("pinnedPost")]
    public PostDto? PinnedPost { get; set; }

    [JsonPropertyName("pronouns")]
    public string? Pronouns { get; init; }

    [JsonPropertyName("status")]
    public ActorStatusDto? Status { get; init; }

    [JsonPropertyName("profileLinks")]
    public List<ProfileLinkDto>? ProfileLinks { get; init; }

    public static List<ProfileLinkDto> MapProfileLinks(IEnumerable<BSkyClone.Models.ProfileLink>? links)
    {
        if (links == null) return new List<ProfileLinkDto>();
        return links
            .OrderBy(l => l.SortOrder)
            .Select(l => new ProfileLinkDto(l.Url, l.Title, l.IconUrl, l.RecordUri, l.RecordCid))
            .ToList();
    }
}

public record MutedByListDto(Guid Id, string Name, string? Purpose);
 
public record UserRelationshipStatusDto(
    bool IsFollowing,
    bool IsFollowedBy,
    bool IsBlocking,
    bool IsBlockedBy,
    bool IsMuted,
    string? FollowingReference = null,
    string? BlockingReference = null
);

public record UserSettingDto(
    string? AdultContentFilter = null,
    bool? EnableAdultContent = null,
    string? SexuallyExplicitFilter = null,
    string? GraphicMediaFilter = null,
    string? NonSexualNudityFilter = null,
    [property: JsonPropertyName("sortReplies")] string? SortReplies = null,
    bool? RequireAltText = null,
    bool? AutoplayVideoGif = null,
    string? AppLanguage = null,
    string? ThemeMode = null,
    bool? NotifyLikes = null,
    bool? NotifyFollowers = null,
    bool? NotifyReplies = null,
    bool? NotifyMentions = null,
    bool? NotifyQuotes = null,
    bool? NotifyReposts = null,
    bool? PushNotifyLikes = null,
    bool? PushNotifyFollowers = null,
    bool? PushNotifyReplies = null,
    bool? PushNotifyMentions = null,
    bool? PushNotifyQuotes = null,
    bool? PushNotifyReposts = null,
    bool? InAppNotifyLikes = null,
    bool? InAppNotifyFollowers = null,
    bool? InAppNotifyReplies = null,
    bool? InAppNotifyMentions = null,
    bool? InAppNotifyQuotes = null,
    bool? InAppNotifyReposts = null,
    bool? NotifyActivity = null,
    bool? PushNotifyActivity = null,
    bool? InAppNotifyActivity = null,
    bool? NotifyLikesOfReposts = null,
    bool? PushNotifyLikesOfReposts = null,
    bool? InAppNotifyLikesOfReposts = null,
    bool? NotifyRepostsOfReposts = null,
    bool? PushNotifyRepostsOfReposts = null,
    bool? InAppNotifyRepostsOfReposts = null,
    bool? NotifyOthers = null,
    bool? PushNotifyOthers = null,
    bool? InAppNotifyOthers = null,
    [property: JsonPropertyName("defaultReplyRestriction")] string? DefaultReplyRestriction = null,
    [property: JsonPropertyName("defaultAllowQuotes")] bool? DefaultAllowQuotes = null,
    int? FontSize = null,
    bool? EnableTrending = null,
    bool? EnableDiscoverVideo = null,
    [property: JsonPropertyName("treeView")] bool? EnableTreeView = null,
    [property: JsonPropertyName("logoutVisibility")] bool? RequireLogoutVisibility = null,
    [property: JsonPropertyName("hideFromDiscover")] bool? HideFromDiscover = null,
    bool? LargerAltBadge = null,
    bool? ShowReplies = null,
    bool? ShowReposts = null,
    bool? ShowQuotePosts = null,
    bool? ShowSampleSavedFeeds = null,
    [property: JsonPropertyName("enabledMediaProviders")] System.Text.Json.JsonElement? EnabledMediaProviders = null,
    [property: JsonPropertyName("selectedInterests")] System.Text.Json.JsonElement? SelectedInterests = null,
    [property: JsonPropertyName("notificationPreferences")] System.Text.Json.JsonElement? NotificationPreferences = null,
    [property: JsonPropertyName("enablePostViewCounts")] bool? EnablePostViewCounts = null,
    [property: JsonPropertyName("enableThreadNumbering")] bool? EnableThreadNumbering = null
)
{
    public static UserSettingDto FromModel(BSkyClone.Models.UserSetting? settings)
    {
        if (settings == null)
        {
            return new UserSettingDto(
                AdultContentFilter: "hide",
                EnableAdultContent: false,
                SexuallyExplicitFilter: "warn",
                GraphicMediaFilter: "warn",
                NonSexualNudityFilter: "show",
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
                ShowSampleSavedFeeds: false,
                EnablePostViewCounts: true,
                EnableThreadNumbering: false
            );
        }

        return new UserSettingDto(
            settings.AdultContentFilter,
            settings.EnableAdultContent,
            settings.SexuallyExplicitFilter,
            settings.GraphicMediaFilter,
            settings.NonSexualNudityFilter,
            settings.SortReplies,
            settings.RequireAltText,
            settings.AutoplayVideoGif,
            settings.AppLanguage,
            settings.ThemeMode,
            settings.NotifyLikes,
            settings.NotifyFollowers,
            settings.NotifyReplies,
            settings.NotifyMentions,
            settings.NotifyQuotes,
            settings.NotifyReposts,
            settings.PushNotifyLikes,
            settings.PushNotifyFollowers,
            settings.PushNotifyReplies,
            settings.PushNotifyMentions,
            settings.PushNotifyQuotes,
            settings.PushNotifyReposts,
            settings.InAppNotifyLikes,
            settings.InAppNotifyFollowers,
            settings.InAppNotifyReplies,
            settings.InAppNotifyMentions,
            settings.InAppNotifyQuotes,
            settings.InAppNotifyReposts,
            settings.NotifyActivity,
            settings.PushNotifyActivity,
            settings.InAppNotifyActivity,
            settings.NotifyLikesOfReposts,
            settings.PushNotifyLikesOfReposts,
            settings.InAppNotifyLikesOfReposts,
            settings.NotifyRepostsOfReposts,
            settings.PushNotifyRepostsOfReposts,
            settings.InAppNotifyRepostsOfReposts,
            settings.NotifyOthers,
            settings.PushNotifyOthers,
            settings.InAppNotifyOthers,
            settings.DefaultReplyRestriction,
            settings.DefaultAllowQuotes,
            settings.FontSize,
            settings.EnableTrending,
            settings.EnableDiscoverVideo,
            settings.EnableTreeView,
            settings.RequireLogoutVisibility,
            settings.HideFromDiscover,
            settings.LargerAltBadge,
            settings.ShowReplies,
            settings.ShowReposts,
            settings.ShowQuotePosts,
            settings.ShowSampleSavedFeeds,
            ParseJson(settings.EnabledMediaProviders),
            ParseJson(settings.SelectedInterests),
            ParseJson(settings.NotificationPreferencesJson),
            settings.EnablePostViewCounts ?? true,
            settings.EnableThreadNumbering ?? false
        );
    }

    public static System.Text.Json.JsonElement? ParseJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
        catch
        {
            return null;
        }
    }
}

public record AuthResponse(
    UserDto User,
    UserSettingDto Settings,
    string Token,
    string RefreshToken,
    bool RememberMe = false
);

public record MutedWordDto(
    int Id,
    string Word,
    string MuteBehavior,
    DateTime? CreatedAt,
    string? Targets = null,
    DateTime? ExpiresAt = null,
    bool ExcludeFollowing = false
);

public record HandshakeResponse(
    UserDto User,
    UserSettingDto Settings,
    List<FeedDto> PinnedLists,
    int UnreadCount,
    List<TrendingTopicDto> TrendingTopics,
    List<MutedWordDto> MutedWords,
    string? Token = null,
    string? RefreshToken = null
);

public record FollowUserResultDto(
    bool Success,
    string? Uri = null,
    string? ErrorMessage = null
);
