using System;
using System.Collections.Generic;

namespace BSkyClone.Models;

public partial class UserSetting
{
    public Guid UserId { get; set; }

    public string? AdultContentFilter { get; set; }

    public bool? EnableAdultContent { get; set; }
    
    public string? SexuallyExplicitFilter { get; set; }
    public string? GraphicMediaFilter { get; set; }
    public string? NonSexualNudityFilter { get; set; }

    public string? SortReplies { get; set; }

    public bool? RequireAltText { get; set; }

    public bool? AutoplayVideoGif { get; set; }

    public string? AppLanguage { get; set; }

    public string? ThemeMode { get; set; }

    public bool? NotifyLikes { get; set; }
    public bool? NotifyFollowers { get; set; }
    public bool? NotifyReplies { get; set; }
    public bool? NotifyMentions { get; set; }
    public bool? NotifyQuotes { get; set; }
    public bool? NotifyReposts { get; set; }

    public bool? PushNotifyLikes { get; set; }
    public bool? PushNotifyFollowers { get; set; }
    public bool? PushNotifyReplies { get; set; }
    public bool? PushNotifyMentions { get; set; }
    public bool? PushNotifyQuotes { get; set; }
    public bool? PushNotifyReposts { get; set; }

    public bool? InAppNotifyLikes { get; set; }
    public bool? InAppNotifyFollowers { get; set; }
    public bool? InAppNotifyReplies { get; set; }
    public bool? InAppNotifyMentions { get; set; }
    public bool? InAppNotifyQuotes { get; set; }
    public bool? InAppNotifyReposts { get; set; }

    // Extended notification settings
    public bool? NotifyActivity { get; set; }
    public bool? PushNotifyActivity { get; set; }
    public bool? InAppNotifyActivity { get; set; }

    public bool? NotifyLikesOfReposts { get; set; }
    public bool? PushNotifyLikesOfReposts { get; set; }
    public bool? InAppNotifyLikesOfReposts { get; set; }

    public bool? NotifyRepostsOfReposts { get; set; }
    public bool? PushNotifyRepostsOfReposts { get; set; }
    public bool? InAppNotifyRepostsOfReposts { get; set; }

    public bool? NotifyOthers { get; set; }
    public bool? PushNotifyOthers { get; set; }
    public bool? InAppNotifyOthers { get; set; }

    public string? DefaultReplyRestriction { get; set; }
    public bool? DefaultAllowQuotes { get; set; }
    public int? FontSize { get; set; }
    public bool? EnableTrending { get; set; }
    public bool? EnableDiscoverVideo { get; set; }
    public bool? EnableTreeView { get; set; }
    public bool? RequireLogoutVisibility { get; set; }
    public bool? LargerAltBadge { get; set; }
    public bool? HideFromDiscover { get; set; }


    /// <summary>
    /// JSON array of selected interest names, e.g., '["Tech","Art","Food"]'
    /// </summary>
    public string? SelectedInterests { get; set; }

    public bool? ShowReplies { get; set; }
    public bool? ShowReposts { get; set; }
    public bool? ShowQuotePosts { get; set; }
    public bool? ShowSampleSavedFeeds { get; set; }

    /// <summary>
    /// JSON array of enabled media providers, e.g., '["YouTube","Spotify"]'
    /// </summary>
    public string? EnabledMediaProviders { get; set; }

    /// <summary>
    /// Cached ATProto notification preferences JSON (including chat, chatRequest, subscribedPost, include filters)
    /// </summary>
    public string? NotificationPreferencesJson { get; set; }

    /// <summary>
    /// Beta feature flag: show private author-only view counts on own posts in thread details.
    /// </summary>
    public bool? EnablePostViewCounts { get; set; }

    /// <summary>
    /// Beta feature flag: show automatic 1/N thread numbering on self-threads and in the thread composer.
    /// </summary>
    public bool? EnableThreadNumbering { get; set; }

    public virtual User User { get; set; } = null!;
}
