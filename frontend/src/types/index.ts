import React from 'react';

// User types
export interface ProfileLink {
    url: string;
    title?: string;
    iconUrl?: string;
    uri?: string;
    cid?: string;
}

export interface ActorStatus {
    status: string;
    isActive: boolean;
    expiresAt?: string;
    uri?: string;
    title?: string;
    description?: string;
    thumb?: string;
    durationMinutes?: number;
    createdAt?: string;
}

export interface DraftPostItem {
    text: string;
    langs?: string[];
    labels?: string[];
    replyRestriction?: string;
    allowQuotes?: boolean;
    externalUrl?: string;
    externalTitle?: string;
    externalDescription?: string;
    quoteUri?: string;
    quoteCid?: string;
}

export interface PostDraft {
    id: string;
    createdAt: string;
    updatedAt: string;
    deviceId?: string;
    deviceName?: string;
    posts: DraftPostItem[];
}

export interface SaveDraftPayload {
    text: string;
    langs?: string[];
    labels?: string[];
    replyRestriction?: string;
    allowQuotes?: boolean;
    externalUrl?: string;
    externalTitle?: string;
    externalDescription?: string;
    quoteUri?: string;
    quoteCid?: string;
    deviceId?: string;
    deviceName?: string;
}

export interface User {
    id: string;
    username: string;
    displayName: string;
    pronouns?: string;
    status?: ActorStatus;
    handle: string; // e.g., "user.bsky.social"
    email?: string;
    avatar?: string;
    coverImage?: string;
    bio?: string;
    location?: string;
    website?: string;
    dateOfBirth?: string;
    emailVerified?: boolean;
    emailConfirmed?: boolean;
    twoFactorEnabled?: boolean;
    isPrivate?: boolean;
    createdAt?: string;
    lastLoginAt?: string;
    followersCount: number;
    followingCount: number;
    postsCount: number;
    isFollowing?: boolean;
    isOnline?: boolean;
    // For simplified author data from posts
    avatarUrl?: string;
    isBlockedBy?: boolean;
    isBlocking?: boolean;
    isMuted?: boolean;
    isRepostsHidden?: boolean;
    role?: 'user' | 'admin';
    listMembershipStatus?: number; // 0: Pending, 1: Accepted, 2: Rejected, null: None
    isVerified?: boolean;
    isFollowedBy?: boolean;
    did?: string;
    followingReference?: string; // at-uri of the follow record
    blockingReference?: string;  // at-uri of the block record
    viewer?: {
        muted?: boolean;
        blockedBy?: boolean;
        blocking?: string; // URI of the block record
        following?: string; // URI of the follow record
    };
    mutedBy?: {
        id: string;
        name: string;
        purpose?: string;
    };
    muteInfo?: {
        isMuted: boolean;
        behavior: string; /* 'warn', 'hide' */
        reason: string;
    };
    labels?: string[];
    pinnedPost?: Post;
    profileLinks?: ProfileLink[];
}

export interface UserListCacheEntry {
    users: User[];
    cursor: string | null;
    hasMore: boolean;
    initialized: boolean;
}

export interface UserSettings {
    userId: string;
    // Accessibility
    requireAltText: boolean;
    largerAltBadge: boolean;
    // Content & Media
    autoplayVideoGif: boolean;
    openTrendingTopics: boolean;
    enableVideoDiscover: boolean;
    sortReplies: 'top' | 'oldest' | 'newest';
    treeView: boolean;
    showReplies: boolean;
    showReposts: boolean;
    showQuotePosts: boolean;
    showSampleSavedFeeds: boolean;
    // External Media Providers
    enabledMediaProviders: string[];
    // Interests
    selectedInterests: string[];
    // Privacy
    logoutVisibility: boolean;
    hideFromDiscover?: boolean;
    // Moderation
    enableAdultContent: boolean;
    adultContentFilter: 'show' | 'warn' | 'hide';
    sexuallyExplicitFilter: 'show' | 'warn' | 'hide';
    graphicMediaFilter: 'show' | 'warn' | 'hide';
    nonSexualNudityFilter: 'show' | 'warn' | 'hide';
    // Notifications Toggles
    notifyLikes: boolean;
    notifyFollowers: boolean;
    notifyReplies: boolean;
    notifyMentions: boolean;
    notifyQuotes: boolean;
    notifyReposts: boolean;
    pushNotifyLikes: boolean;
    pushNotifyFollowers: boolean;
    pushNotifyReplies: boolean;
    pushNotifyMentions: boolean;
    pushNotifyQuotes: boolean;
    pushNotifyReposts: boolean;
    inAppNotifyLikes: boolean;
    inAppNotifyFollowers: boolean;
    inAppNotifyReplies: boolean;
    inAppNotifyMentions: boolean;
    inAppNotifyQuotes: boolean;
    inAppNotifyReposts: boolean;
    // Extended notification types
    notifyActivity: boolean;
    pushNotifyActivity: boolean;
    inAppNotifyActivity: boolean;
    notifyLikesOfReposts: boolean;
    pushNotifyLikesOfReposts: boolean;
    inAppNotifyLikesOfReposts: boolean;
    notifyRepostsOfReposts: boolean;
    pushNotifyRepostsOfReposts: boolean;
    inAppNotifyRepostsOfReposts: boolean;
    notifyOthers: boolean;
    pushNotifyOthers: boolean;
    inAppNotifyOthers: boolean;
    // Branding/UI
    appLanguage: string;
    primaryLanguage: string;
    themeMode: 'system' | 'light' | 'dark';
    fontSize?: number;
    // Interaction Settings
    defaultReplyRestriction?: string;
    defaultAllowQuotes?: boolean;
    notificationPreferences?: Record<string, NotificationPreferenceEntry>;
    // Beta features
    enablePostViewCounts?: boolean;
    enableThreadNumbering?: boolean;
}

export interface NotificationPreferenceEntry {
    list?: boolean;
    push?: boolean;
    include?: 'all' | 'follows' | 'accepted' | string;
}

export interface LinkPreview {
    title: string;
    description: string;
    image?: string;
    url: string;
    domain: string;
}

export interface PostImage {
    id?: string;
    url: string;
    alt?: string;
}

export interface PostVideo {
    id?: string;
    url: string;
    thumbnail?: string;
    alt?: string;
}

export interface PostMedia {
    id?: string;
    url: string;
    altText?: string;
    type?: string;
    thumbnailUrl?: string;
}

export interface Facet {
    index: {
        byteStart: number;
        byteEnd: number;
    };
    features: {
        $type: string;
        did?: string;
        uri?: string;
        tag?: string;
    }[];
}

// Post types
export interface Post {
    id: string;
    author: Partial<User> & { id: string; username: string; handle: string; displayName: string; avatarUrl?: string };
    content: string;
    facets?: Facet[];
    images?: PostImage[];
    imageUrls?: string[]; // From backend
    media?: PostMedia[]; // From backend
    videoUrl?: string; // From backend
    video?: PostVideo;
    linkPreview?: LinkPreview;
    createdAt: string;
    editedAt?: string;
    likesCount: number;
    repostsCount: number;
    bookmarksCount: number;
    repliesCount: number;
    quotesCount: number;
    viewCount?: number;
    opThreadPostIndex?: number;
    opThreadPostCount?: number;
    isLiked?: boolean; isReposted?: boolean;
    likeUri?: string;
    isBookmarked?: boolean;
    listCaption?: string; // For curated lists
    isDeleted?: boolean;
    replyToPostId?: string;
    replyToHandle?: string;
    rootPostId?: string;
    quotePostId?: string;
    quotePost?: Post;
    parentPost?: Post;
    rootPost?: Post;
    addedByUserId?: string; // For curated lists
    tags?: string[];
    muteInfo?: {
        isMuted: boolean;
        behavior: 'hide' | 'warn' | 'none';
        reason?: string;
    };
    canReply?: boolean;
    replyRestriction?: string;
    allowQuotes?: boolean;
    language?: string;
    repostedBy?: Partial<User>;
    lastUpdated?: string; // ISO string for local cross-event ordering
    lastInteractedAt?: string; // ISO string for SignalR cooldown protection
    uri?: string;
    tid?: string;
    cid?: string;
    viewer?: {
        like?: string;
        repost?: string;
        replyDisabled?: boolean;
        embeddingDisabled?: boolean;
        threadMuted?: boolean;
    };
    isPinned?: boolean;
    isLinkPreviewPending?: boolean;
    labels?: string[];
}

export interface PostVersion {
    versionNumber: number;
    content?: string;
    facets?: Facet[];
    altTexts?: string[];
    createdAt?: string;
    isCurrent: boolean;
    cid?: string;
}

export interface SuggestedUser {
    did: string;
    handle: string;
    displayName?: string;
    description?: string;
    avatar?: string;
    viewer?: {
        following?: string;
        followedBy?: string;
    };
}

// Comment/Reply types
export interface Comment {
    id: string;
    postId: string;
    author: User;
    content: string;
    createdAt: string;
    likesCount: number;
    isLiked?: boolean;
}

// Notification types
export type NotificationType = 'like' | 'repost' | 'follow' | 'mention' | 'reply' | 'quote' | 'system' | 'System' | 'list_invitation';

export interface Notification {
    id: string; // CID or URI
    uri: string;
    cid: string;
    type: 'like' | 'repost' | 'follow' | 'reply' | 'mention' | 'quote' | 'list_invitation' | 'system';
    reason: 'like' | 'repost' | 'follow' | 'reply' | 'mention' | 'quote' | 'list_invitation' | string;
    reasonSubject?: string; // URI of the subject
    sender: User;
    content?: string;
    title?: string;
    postId?: string; // Tail of URI for subject
    tid?: string; // TID for subject
    postAuthorHandle?: string;
    subjectUri?: string;
    listId?: string; // For list invitations
    invitationStatus?: number; // 0: Pending, 1: Accepted, 2: Rejected
    isRead: boolean;
    createdAt: string;
    record?: any;
    postText?: string;
    postImage?: string;
}

export interface MutedWord {
    id: number;
    word: string;
    muteBehavior: string;
    targets?: string;
    expiresAt?: string;
    excludeFollowing?: boolean;
    createdAt?: string;
}

// Trending topic types
export interface TrendingTopic {
    id: string;
    hashtag: string;
    displayName?: string;
    description?: string;
    postsCount: number;
    category?: string;
    link?: string;
    uri?: string;
}

export interface TrendingAccount {
    id: string;
    displayName: string;
    handle: string;
    postsCount: string;
    category: string;
    followersAvatars: string[];
    type: string;
    isPromoted?: boolean;
    timeAgo?: string;
    hoursAgo?: number;
}

// Feed types
export interface Feed {
    id: string;
    /** Bluesky AT URI or "following" for the timeline; prefer with feedActionKey() for API routes. */
    uri?: string;
    tid?: string;
    cid?: string;
    name: string;
    description: string;
    handle: string;
    avatar?: string;
    avatarUrl?: string;
    followersCount: number;
    subscribersCount?: number;
    likeCount?: number;
    isSubscribed?: boolean;
    isPinned?: boolean; // For UI state in FeedsPage/ProfilePage
    isLiked?: boolean; // Whether the current user has liked this feed generator
    likeUri?: string; // AT URI of the like record
    pinnedOrder?: number;
    creator?: {
        id: string;
        did?: string;
        handle: string;
        displayName: string;
        avatarUrl?: string;
    };
}

export interface MessageReaction {
    userId: string;
    emoji: string;
    displayName?: string;
}

export interface Message {
    id: string;
    conversationId: string;
    senderId: string;
    content?: string;
    facets?: Facet[];
    imageUrl?: string;
    createdAt: string;
    isRead: boolean;
    isModified?: boolean;
    isRecalled?: boolean;
    isSending?: boolean; // optimistic UI flag — true while awaiting SignalR confirmation
    sender?: Partial<User>;
    linkPreview?: LinkPreview;
    replyTo?: Message;
    reactions?: MessageReaction[];
    tid?: string;
    type?: string;
    rev?: string;
    metadata?: Record<string, string>;
}

export interface Conversation {
    id: string;
    participants: User[];
    lastMessage: Message | null;
    unreadCount: number;
    createdAt: string;
    isAccepted?: boolean;
    groupName?: string;
    joinLink?: {
        id: string;
        link: string | null;
        requireApproval: boolean;
        joinRule: string;
        createdAt?: string;
        disabled?: boolean;
    };
    muted?: boolean;
    locked?: boolean;
    // First participant is considered the owner/admin of the group
}

export type UserDto = User;

// List types
export interface ListDto {
    id: string; // Tail of URI
    uri: string;
    cid: string;
    ownerId: string; // Creator DID
    owner?: User; 
    creator?: User; // ATProto native
    name: string;
    description?: string;
    purpose?: string; // e.g., "app.bsky.graph.defs#curatelist"
    avatarUrl?: string; // Local legacy
    avatar?: string; // ATProto native
    membersCount: number;
    postsCount: number;
    createdAt: string;
    isPinned: boolean;
    isOwner: boolean;
    viewer?: {
        muted?: boolean;
        blocked?: string;
    };
}

export interface CreateListDto {
    name: string;
    description?: string;
    purpose?: string;
    avatar?: string;
}

export interface UpdateListDto {
    name?: string;
    description?: string;
    avatar?: string;
}

export interface ListItemDto {
    id?: string; // URI of the listitem record
    uri?: string;
    userId: string;
    user: User;
    joinedAt: string;
}

// Redux State Types
export interface AuthState {
    user: User | null;
    settings: UserSettings | null;
    isAuthenticated: boolean;
    isLoading: boolean;
    isSessionSettled: boolean;
    isInitializing: boolean;
    isReverifying: boolean;
    showSyncOverlay: boolean; // Controls the visible "Re-syncing session" overlay (silent syncs skip this)
    error: string | null;
    savedAccounts: any[]; // Using any[] to avoid circular dependency if StoredAccount was imported, but we'll use a local type in authSlice
}

export interface ThemeState {
    mode: 'light' | 'dark';
    colorMode: 'system' | 'light' | 'dark';
    darkVariant: 'dim' | 'dark';
    fontFamily: 'system' | 'ui';
    fontSize: 'sm' | 'md' | 'lg';
}

export interface PostsState {
    posts: Post[];
    threadPosts: Post[]; // Separate array for post threads to avoid pollution
    discoverPosts: Post[];
    trendingPosts: Post[];
    bookmarkedPosts: Post[];
    isLoading: boolean;
    isThreadLoading: boolean;
    isRepliesLoading: boolean;
    timelineLoading: boolean;
    discoverLoading: boolean;
    bookmarkedLoading: boolean;
    bookmarkedFetched: boolean;
    error: string | null;
    bookmarkedError: string | null;
    threadError: string | null;
    hasMore: boolean;
    discoverHasMore: boolean;
    actionLoading: Record<string, boolean>;
    lastTimelineFetch: number;
    lastDiscoverFetch: number;
    cursor: string | null;
    discoverCursor: string | null;
    lastUpdated?: string;
    lastUserPostsFetch: number;
    lastUserPostsUserId: string | null;
    lastUserPostsType: string | null;
    searchPostsByTab: Record<string, Post[]>;
    searchHasMoreByTab: Record<string, boolean>;
    searchFetchedByTab: Record<string, boolean>;
    interactionTruth: Record<string, Partial<Post>>;
}

export interface UserState {
    profile: User | null; // Current viewing profile
    users: User[]; // General purpose users list
    suggestedUsers: User[]; // Suggested users to follow
    mutedWords: MutedWord[];
    mutedUsers: User[]; // Muted accounts list
    blockedUsers: User[]; // Blocked accounts list
    followersOwnerId: string | null;
    followers: User[]; // Followers of active profile
    followingOwnerId: string | null;
    followingUsers: User[]; // Following of active profile
    followersInitializedOwnerId: string | null;
    followingInitializedOwnerId: string | null;
    followersLoading: boolean;
    followingLoading: boolean;
    followersCache: Record<string, UserListCacheEntry>;
    followingCache: Record<string, UserListCacheEntry>;
    selectedInterests: string[];
    searchResults: User[];
    activeProfileTab?: string;
    profileIdentifier: string | null;
    isLoading: boolean;
    searchLoading: boolean;
    interestsLoading: boolean;
    interestsSaving?: boolean;
    interestsToastTimestamp?: number | null;
    error: string | null;
    actionLoading: Record<string, boolean>;
    cursor: string | null;
    hasMore: boolean;
    mutedCursor: string | null;
    mutedHasMore: boolean;
    blockedCursor: string | null;
    blockedHasMore: boolean;
    followersCursor: string | null;
    followersHasMore: boolean;
    followingCursor: string | null;
    followingHasMore: boolean;
    searchResultsByTab: Record<string, User[]>;
    searchHasMoreByTab: Record<string, boolean>;
    searchFetchedByTab: Record<string, boolean>;
    mutedWordsInitialized: boolean;
    handshakeSettled: boolean;
}

export interface NotificationsState {
    notifications: Notification[];
    unreadCount: number;
    isLoading: boolean;
    error: string | null;
}

export interface TrendingState {
    topics: TrendingTopic[];
    accounts: TrendingAccount[];
    interests: string[];
    isLoading: boolean;
    error: string | null;
}

export interface LanguageState {
    appLanguage: string;
    primaryLanguage: string;
    contentLanguages: string[];
}

export interface ModalsState {
    createPost: any;
    editProfile: boolean;
    mobileMenu: boolean;
    imageViewer: {
        isOpen: boolean;
        images: { url: string; altText?: string }[];
        currentIndex: number;
    };
    reply: {
        isOpen: boolean;
        post: Post | null;
    };
    confirmation: {
        isOpen: boolean;
        title: string;
        message: string;
        onConfirm?: () => void;
    };
    sharePost: {
        isOpen: boolean;
        post: Post | null;
    };
    editPost: {
        isOpen: boolean;
        post: Post | null;
    };
    quote: {
        isOpen: boolean;
        post: Post | null;
    };
    addToList: {
        isOpen: boolean;
        user: User | null;
    };
}

// Component Props Types
export interface ButtonProps {
    children: React.ReactNode;
    variant?: 'primary' | 'secondary' | 'outline' | 'ghost' | 'danger';
    size?: 'sm' | 'md' | 'lg';
    fullWidth?: boolean;
    disabled?: boolean;
    loading?: boolean;
    onClick?: React.MouseEventHandler<HTMLButtonElement>;
    type?: 'button' | 'submit' | 'reset';
    className?: string;
}

export interface InputProps {
    type?: string;
    name?: string;
    placeholder?: string;
    value: string;
    onChange: (e: React.ChangeEvent<HTMLInputElement>) => void;
    label?: string;
    error?: string;
    disabled?: boolean;
    required?: boolean;
    className?: string;
    icon?: React.ReactNode;
    max?: string | number;
    min?: string | number;
    maxLength?: number;
}

export interface AvatarProps {
    src?: string;
    alt: string;
    size?: 'xs' | 'sm' | 'md' | 'lg' | 'xl' | '2xl' | number;
    online?: boolean;
    hasBorder?: boolean;
    borderColor?: string;
    isLive?: boolean;
    className?: string;
}

// Auth form types
export interface SignUpFormData {
    email: string;
    password: string;
    dateOfBirth: string; // ISO date string
    username: string; // Handle
    hostingProvider: string;
    verificationPhone?: string;
    verificationCode?: string;
}

export interface LoginFormData {
    identifier: string; // email or username
    password: string;
    rememberMe?: boolean;
}
