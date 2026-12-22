import { createSlice, createAsyncThunk, PayloadAction, ActionReducerMapBuilder } from '@reduxjs/toolkit';
import { Feed, Post, TrendingTopic } from '../../types';
import { RootState } from '../store';
import { matchesPost } from '../../utils/postUtils';
import { API_BASE_URL } from '../../constants';
import { feedActionKey, feedsMatchRouteKey } from '../../utils/feedKeys';
import { mapAtProtoPostToPost } from '../../utils/postMapper';
import { seedInteractionTruth, hydrateInteractionsAsync, deletePost } from './postsSlice';

const REMOTE_METADATA_FALLBACK_DESCRIPTION = 'Remote feed metadata is temporarily unavailable.';

const getAccountKey = (key: string, did?: string) => did ? `${key}_${did.replace(/:/g, '_')}` : key;


const isRemoteMetadataFallback = (feed: Feed): boolean =>
    (feed.description || '').trim().toLowerCase() === REMOTE_METADATA_FALLBACK_DESCRIPTION.toLowerCase();

const applyVisualMetadata = (target: Feed, source: Feed) => {
    target.name = source.name || target.name;
    target.description = source.description || target.description;
    target.handle = source.handle || target.handle;
    target.avatarUrl = source.avatarUrl || source.avatar || target.avatarUrl;
    target.avatar = source.avatar || source.avatarUrl || target.avatar;
    target.uri = source.uri || target.uri;
};

const getPostIdentityKey = (post?: Partial<Post> | null): string => {
    if (!post) return '';
    if (post.uri) return `uri:${post.uri}`;
    if (post.tid) return `tid:${post.tid}`;
    if (post.id) return `id:${post.id}`;
    if (post.cid) return `cid:${post.cid}`;
    return '';
};

const mergeUserSnapshot = (existingUser: any, incomingUser: any) => {
    if (!existingUser) return incomingUser;
    if (!incomingUser) return existingUser;

    return {
        ...existingUser,
        ...incomingUser,
        isFollowing: incomingUser.isFollowing ?? existingUser.isFollowing,
        isFollowedBy: incomingUser.isFollowedBy ?? existingUser.isFollowedBy,
        followingReference: incomingUser.followingReference ?? existingUser.followingReference,
    };
};

const mergePostSnapshot = (existingPost: Post, incomingPost: Post): Post => ({
    ...existingPost,
    ...incomingPost,
    author: incomingPost.author ? mergeUserSnapshot(existingPost.author, incomingPost.author) : existingPost.author,
    repostedBy: incomingPost.repostedBy ? mergeUserSnapshot(existingPost.repostedBy, incomingPost.repostedBy) : existingPost.repostedBy,
    quotePost: incomingPost.quotePost
        ? existingPost.quotePost
            ? mergePostSnapshot(existingPost.quotePost, incomingPost.quotePost)
            : incomingPost.quotePost
        : existingPost.quotePost,
    parentPost: incomingPost.parentPost
        ? existingPost.parentPost
            ? mergePostSnapshot(existingPost.parentPost, incomingPost.parentPost)
            : incomingPost.parentPost
        : existingPost.parentPost,
    images: incomingPost.images?.length ? incomingPost.images : existingPost.images,
    imageUrls: incomingPost.imageUrls?.length ? incomingPost.imageUrls : existingPost.imageUrls,
    media: incomingPost.media?.length ? incomingPost.media : existingPost.media,
    video: incomingPost.video ?? existingPost.video,
    videoUrl: incomingPost.videoUrl ?? existingPost.videoUrl,
    linkPreview: incomingPost.linkPreview ?? existingPost.linkPreview,
    likesCount: incomingPost.likesCount ?? existingPost.likesCount,
    repostsCount: incomingPost.repostsCount ?? existingPost.repostsCount,
    repliesCount: incomingPost.repliesCount ?? existingPost.repliesCount,
    quotesCount: incomingPost.quotesCount ?? existingPost.quotesCount,
    bookmarksCount: incomingPost.bookmarksCount ?? existingPost.bookmarksCount,
    isLiked: incomingPost.isLiked ?? existingPost.isLiked,
    isReposted: incomingPost.isReposted ?? existingPost.isReposted,
    isBookmarked: incomingPost.isBookmarked ?? existingPost.isBookmarked,
});

const normalizeFeedPosts = (incoming: any[], existing: Post[] = []): Post[] => {
    const byKey = new Map<string, Post>();

    existing.forEach((post) => {
        const key = getPostIdentityKey(post);
        if (key) byKey.set(key, post);
    });

    incoming.map((p: any) => mapAtProtoPostToPost(p)).forEach((post) => {
        const key = getPostIdentityKey(post);
        if (!key) return;
        const existingPost = byKey.get(key);
        byKey.set(key, existingPost ? mergePostSnapshot(existingPost, post) : post);
    });

    return Array.from(byKey.values());
};

interface FeedsState {
    feeds: Feed[];
    subscribedFeeds: Feed[];
    searchResults: Feed[];
    pinnedFeedIds: string[];
    activeFeedId: string | null;
    activeTab: string;
    feedPosts: Record<string, Post[]>;
    recommendedFeeds: Feed[];
    recommendedCursor: string | null;
    isLoading: boolean;
    feedLoading: Record<string, boolean>; // per-feed loading flag for pagination
    searchLoading: boolean;
    error: string | null;
    hasMoreSearch: boolean;
    actionLoading: Record<string, boolean>;
    feedHasMore: Record<string, boolean>;
    feedCursors: Record<string, string | null>;
    feedLastFetch: Record<string, number>;
    infoLoading: Record<string, boolean>;
    infoError: Record<string, string | null>;
    userFeeds: Feed[];
    userFeedsLoading: boolean;
    lastSubscribedFeedsFetch: number;
    isFetchingSubscribed: boolean;
    lastFetchDid: string;
    trendingFeeds: Feed[];
}

const initialState: FeedsState = {
    feeds: [],
    subscribedFeeds: [],
    searchResults: [],
    pinnedFeedIds: [],
    activeFeedId: null,
    activeTab: localStorage.getItem('home_active_tab') || 'following', 
    feedPosts: {},
    recommendedFeeds: [],
    recommendedCursor: null,
    isLoading: false,
    feedLoading: {},
    searchLoading: false,
    error: null,
    hasMoreSearch: true,
    actionLoading: {},
    feedHasMore: {},
    feedCursors: {},
    feedLastFetch: {},
    infoLoading: {},
    infoError: {},
    userFeeds: [],
    userFeedsLoading: false,
    lastSubscribedFeedsFetch: 0,
    isFetchingSubscribed: false,
    lastFetchDid: localStorage.getItem('feeds_last_did') || '',
    trendingFeeds: [],
};

// Internal helper to get initial state with hydration
const getHydratedState = (initial: FeedsState): FeedsState => {
    const did = localStorage.getItem('feeds_last_did');
    if (!did) return initial;

    try {
        return {
            ...initial,
            subscribedFeeds: JSON.parse(localStorage.getItem(getAccountKey('feeds_subscribed', did)) || '[]'),
            pinnedFeedIds: JSON.parse(localStorage.getItem(getAccountKey('feeds_pinned_ids', did)) || '[]'),
            // NOTE: Do NOT restore lastSubscribedFeedsFetch from localStorage.
            // This ensures that on fresh app load (e.g. returning after a day), we always
            // re-fetch from the backend rather than treating stale localStorage data as fresh.
            lastSubscribedFeedsFetch: 0,
            lastFetchDid: did,
        };
    } catch (e) {
        return initial;
    }
};

const persistSubscribedFeeds = (state: FeedsState) => {
    const currentDid = state.lastFetchDid || localStorage.getItem('feeds_last_did');
    if (currentDid) {
        localStorage.setItem(getAccountKey('feeds_subscribed', currentDid), JSON.stringify(state.subscribedFeeds));
        localStorage.setItem(getAccountKey('feeds_pinned_ids', currentDid), JSON.stringify(state.pinnedFeedIds));
    }
};


export const fetchTrendingFeeds = createAsyncThunk<
    Feed[],
    { limit?: number } | void,
    { rejectValue: string }
>(
    'feeds/fetchTrendingFeeds',
    async (params, { rejectWithValue }: { rejectWithValue: (value: string) => any }) => {
        try {
            const limit = params && typeof params === 'object' ? params.limit : 10;
            const response = await fetch(`${API_BASE_URL}/feeds/trending?limit=${limit}`, { credentials: 'include' });
            const data = await response.json().catch(() => ({}));
            console.log('feedsSlice: fetchTrendingFeeds returned:', data);
            if (!response.ok) return rejectWithValue(data.message || `Failed to fetch trending feeds (Status: ${response.status})`);
            return data.feeds || data;
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const fetchRecommendedFeeds = createAsyncThunk<
    { feeds: Feed[], cursor: string | null },
    { cursor?: string | null, limit?: number } | void,
    { rejectValue: string }
>(
    'feeds/fetchRecommendedFeeds',
    async (params, { rejectWithValue }: { rejectWithValue: (value: string) => any }) => {
        try {
            const cursor = params && typeof params === 'object' ? params.cursor : null;
            const limit = (params && typeof params === 'object' && typeof params.limit === 'number') ? params.limit : 10;

            let url = `${API_BASE_URL}/feeds/recommended?limit=${limit}`;
            if (cursor) url += `&cursor=${encodeURIComponent(cursor)}`;

            const response = await fetch(url);
            const data = await response.json().catch(() => ({}));
            
            if (!response.ok) return rejectWithValue(data.message || `Failed to fetch recommended feeds (Status: ${response.status})`);
            
            // Backend now returns PagedFeedsDto { feeds, cursor }
            return {
                feeds: data.feeds || data, // Fallback for backward compatibility if backend not updated yet
                cursor: data.cursor || null
            };
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const fetchSubscribedFeeds = createAsyncThunk<
    Feed[],
    { bypassThrottle?: boolean } | void,
    { rejectValue: string }
>(
    'feeds/fetchSubscribedFeeds',
    async (params, { rejectWithValue, getState }: { rejectWithValue: (value: string) => any, getState: () => any }) => {
        try {
            const now = Date.now();
            const response = await fetch(`${API_BASE_URL}/feeds/subscribed?t=${now}`);
            const data = await response.json().catch(() => ([]));
            console.log('feedsSlice: fetchSubscribedFeeds returned:', data);
            if (!response.ok) return rejectWithValue((data as any).message || `Failed to fetch subscribed feeds (Status: ${response.status})`);
            return data;
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    },
    {
        condition: (params, { getState }) => {
            const state = getState() as RootState;
            const bypassThrottle = params && typeof params === 'object' ? params.bypassThrottle : false;
            const currentDid = state.auth.user?.did;
            const now = Date.now();

            // Throttle: don't fetch more than once every 5 minutes unless explicitly bypassed OR account changed
            // Using 5 min (not 10s) ensures that after a day away, the feeds are always re-fetched on page load.
            const THROTTLE_MS = 5 * 60 * 1000; // 5 minutes
            const isSameAccount = currentDid && state.feeds.lastFetchDid === currentDid;
            const isFresh = state.feeds.lastSubscribedFeedsFetch && (now - state.feeds.lastSubscribedFeedsFetch < THROTTLE_MS);
            const isPending = state.feeds.isFetchingSubscribed;

            if (!bypassThrottle && isSameAccount && (isFresh || isPending)) {
                console.log(`feedsSlice: fetchSubscribedFeeds skipped (throttled or pending)`);
                return false;
            }
            return true;
        }
    }
);

export const fetchUserFeeds = createAsyncThunk<
    Feed[],
    string,
    { rejectValue: string }
>(
    'feeds/fetchUserFeeds',
    async (actor: string, { rejectWithValue }) => {
        try {
            const response = await fetch(`${API_BASE_URL}/feeds/actor/${actor}`);
            const data = await response.json().catch(() => ([]));
            if (!response.ok) return rejectWithValue((data as any).message || `Failed to fetch user feeds (Status: ${response.status})`);
            return data;
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const saveFeed = createAsyncThunk<
    boolean,
    string,
    { rejectValue: string }
>(
    'feeds/save',
    async (feedId: string, { rejectWithValue, getState }: { rejectWithValue: (value: string) => any, getState: () => any }) => {
        console.log('saveFeed thunk started for:', feedId);
        try {
            const response = await fetch(`${API_BASE_URL}/feeds/save/${encodeURIComponent(feedId)}`, {
                method: 'POST'
            });
            const data = await response.json().catch(() => ({}));
            if (!response.ok) return rejectWithValue(data.message || `Failed to save feed (Status: ${response.status})`);
            return data;
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const unsaveFeed = createAsyncThunk<
    boolean,
    string,
    { rejectValue: string }
>(
    'feeds/unsave',
    async (feedId: string, { rejectWithValue, getState }: { rejectWithValue: (value: string) => any, getState: () => any }) => {
        console.log('unsaveFeed thunk started for:', feedId);
        try {
            const response = await fetch(`${API_BASE_URL}/feeds/unsave/${encodeURIComponent(feedId)}`, {
                method: 'DELETE'
            });
            const data = await response.json().catch(() => ({}));
            if (!response.ok) return rejectWithValue(data.message || `Failed to unsave feed (Status: ${response.status})`);
            return data;
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const pinFeed = createAsyncThunk<
    boolean,
    string,
    { rejectValue: string }
>(
    'feeds/pin',
    async (feedId: string, { rejectWithValue, getState }: { rejectWithValue: (value: string) => any, getState: () => any }) => {
        console.log('pinFeed thunk started for:', feedId);
        try {
            const response = await fetch(`${API_BASE_URL}/feeds/pin/${encodeURIComponent(feedId)}`, {
                method: 'POST'
            });
            const data = await response.json().catch(() => ({}));
            if (!response.ok) return rejectWithValue(data.message || `Failed to pin feed (Status: ${response.status})`);
            
            // Bypass throttle for subsequent fetch to ensure UI is in sync
            // wait a tiny bit for backend proxy to settle if needed (optional)
            // await new Promise(resolve => setTimeout(resolve, 500));
            
            return data;
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const unpinFeed = createAsyncThunk<
    boolean,
    string,
    { rejectValue: string }
>(
    'feeds/unpin',
    async (feedId: string, { rejectWithValue, getState }: { rejectWithValue: (value: string) => any, getState: () => any }) => {
        console.log('unpinFeed thunk started for:', feedId);
        try {
            const response = await fetch(`${API_BASE_URL}/feeds/unpin/${encodeURIComponent(feedId)}`, {
                method: 'DELETE'
            });
            const data = await response.json().catch(() => ({}));
            if (!response.ok) return rejectWithValue(data.message || `Failed to unpin feed (Status: ${response.status})`);
            
            // Bypass throttle for subsequent fetch to ensure UI is in sync
            // await new Promise(resolve => setTimeout(resolve, 500));
            
            return data;
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const reorderFeeds = createAsyncThunk<
    boolean,
    string[],
    { rejectValue: string }
>(
    'feeds/reorder',
    async (feedIds: string[], { rejectWithValue }: { rejectWithValue: (value: string) => any }) => {
        try {
            const response = await fetch(`${API_BASE_URL}/feeds/reorder`, {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json'
                },
                body: JSON.stringify(feedIds)
            });
            const data = await response.json().catch(() => ({}));
            if (!response.ok) return rejectWithValue(data.message || `Failed to reorder feeds (Status: ${response.status})`);
            return data;
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const reorderPinnedFeeds = createAsyncThunk<
    boolean,
    string[],
    { rejectValue: string }
>(
    'feeds/reorderPinned',
    async (orderedKeys: string[], { rejectWithValue }: { rejectWithValue: (value: string) => any }) => {
        try {
            const response = await fetch(`${API_BASE_URL}/feeds/reorder-pinned`, {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json'
                },
                body: JSON.stringify(orderedKeys)
            });
            const data = await response.json().catch(() => ({}));
            if (!response.ok) return rejectWithValue(data.message || `Failed to reorder pinned feeds (Status: ${response.status})`);
            return data;
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const likeFeed = createAsyncThunk<
    { isLiked: boolean, likeUri?: string },
    { feedId: string, isLiked?: boolean, likeUri?: string },
    { rejectValue: string }
>(
    'feeds/like',
    async ({ feedId, isLiked, likeUri }, { rejectWithValue }) => {
        try {
            let url = `${API_BASE_URL}/feeds/like/${encodeURIComponent(feedId)}`;
            const params = new URLSearchParams();
            if (isLiked !== undefined) params.append('isLiked', isLiked.toString());
            if (likeUri) params.append('likeUri', likeUri);
            
            const query = params.toString();
            if (query) url += `?${query}`;

            const response = await fetch(url, { method: 'POST' });
            const data = await response.json().catch(() => ({}));
            if (!response.ok) return rejectWithValue(data.message || `Failed to like feed (Status: ${response.status})`);
            return data;
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const fetchFeedInfo = createAsyncThunk<
    Feed,
    string,
    { rejectValue: string }
>(
    'feeds/fetchInfo',
    async (feedId: string, { rejectWithValue }: { rejectWithValue: (value: string) => any }) => {
        try {
            const isRemoteKey = feedId.startsWith('at://') || feedId === 'following' || feedId === 'discover';
            const url = isRemoteKey
                ? `${API_BASE_URL}/feeds/resolve?uri=${encodeURIComponent(feedId)}`
                : `${API_BASE_URL}/feeds/info/${feedId}`;
            const response = await fetch(url, { credentials: 'include' });
            const data = await response.json().catch(() => ({}));
            console.log('feedsSlice: fetchFeedInfo returned for ID', feedId, ':', data);
            if (!response.ok) return rejectWithValue(data.message || `Failed to fetch feed info (Status: ${response.status})`);
            return data;
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const searchFeeds = createAsyncThunk<
    Feed[],
    { query: string, skip: number, take: number },
    { rejectValue: string }
>(
    'feeds/search',
    async ({ query, skip, take }: { query: string, skip: number, take: number }, { rejectWithValue }: { rejectWithValue: (value: string) => any }) => {
        try {
            const response = await fetch(`${API_BASE_URL}/feeds/search?query=${encodeURIComponent(query)}&skip=${skip}&take=${take}`);
            const data = await response.json().catch(() => ([]));
            if (!response.ok) return rejectWithValue((data as any).message || `Failed to search feeds (Status: ${response.status})`);
            return data;
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

/**
 * [NEW] Unified Feed Streaming
 */
export const fetchFeedPostsStreaming = (
    { feedId, skip = 0, take = 30, refresh = false, cursor }: { feedId: string; skip: number; take?: number; refresh?: boolean; cursor?: string | null },
    onPostReceived: (post: Post) => void,
    onComplete: (nextCursor: string | null) => void,
    onError: (err: any) => void
) => async (dispatch: any) => {
    console.log(`[feedsSlice] Starting stream for ${feedId}, skip: ${skip}, take: ${take}`);
    
    // Mark as loading at the start
    dispatch({ type: 'feeds/setFeedLoading', payload: { feedId, isLoading: true } });
    
    try {
        const url = new URL(`${API_BASE_URL}/unified-feed`);
        url.searchParams.set('feedId', feedId);
        url.searchParams.set('skip', String(skip));
        url.searchParams.set('take', String(take));
        url.searchParams.set('stream', 'true');
        if (refresh) url.searchParams.set('refresh', 'true');
        if (cursor) url.searchParams.set('cursor', cursor);

        const response = await fetch(url.toString(), { credentials: 'include' });
        if (!response.ok) throw new Error(`Feed stream failed: ${response.status}`);

        const reader = response.body?.getReader();
        if (!reader) throw new Error('Response body is null');

        const decoder = new TextDecoder();
        let buffer = '';
        let postCount = 0;
        let pendingHydration: Post[] = [];

        const flushHydration = () => {
            if (pendingHydration.length === 0) return;
            const batch = pendingHydration;
            pendingHydration = [];
            dispatch((hydrateInteractionsAsync as any)(batch));
        };

        while (true) {
            const { done, value } = await reader.read();
            if (done) break;

            buffer += decoder.decode(value, { stream: true });
            const lines = buffer.split('\n');
            buffer = lines.pop() || '';

            for (const line of lines) {
                if (!line.trim()) continue;
                try {
                    const postData = JSON.parse(line);
                    if (postData.__cursor__) continue;
                    const mapped = mapAtProtoPostToPost(postData);
                    onPostReceived(mapped);
                    // Use plain action object to avoid feedsSlice forward-reference issue
                    dispatch({ type: 'feeds/appendStreamedPost', payload: { feedId, post: mapped } });
                    dispatch(seedInteractionTruth([mapped]));
                    pendingHydration.push(mapped);
                    if (pendingHydration.length >= 10) {
                        flushHydration();
                    }
                    postCount++;
                } catch (e) {
                    console.warn('[feedsSlice] Feed stream parse error:', e);
                }
            }
        }
        flushHydration();
        
        console.log(`[feedsSlice] Stream completed for ${feedId}, received ${postCount} posts`);
        
        // Update hasMore: full page received means there is likely more; fewer means end of feed
        if (postCount >= take) {
            dispatch({ type: 'feeds/setFeedHasMore', payload: { feedId, hasMore: true } });
        } else {
            dispatch({ type: 'feeds/setFeedHasMore', payload: { feedId, hasMore: false } });
        }
        
        onComplete(null);
    } catch (e: any) {
        console.error('[feedsSlice] fetchFeedPostsStreaming failed:', e);
        onError(e);
    } finally {
        // Always clear the loading flag so Feed.tsx isFetchingRef can reset
        dispatch({ type: 'feeds/setFeedLoading', payload: { feedId, isLoading: false } });
    }
};

export const fetchFeedPosts = createAsyncThunk<
    { feedId: string; posts: Post[]; isMore: boolean; cursor: string | null },
    { feedId: string; skip: number; take?: number; cursor?: string | null; refresh?: boolean },
    { rejectValue: string }
>(
    'feeds/fetchPosts',
    async ({ feedId, skip, take = 5, cursor, refresh = false }: { feedId: string; skip: number; take?: number, cursor?: string | null, refresh?: boolean }, { rejectWithValue, dispatch }: { rejectWithValue: (value: string) => any, dispatch: any }) => {
        try {
            let url = `${API_BASE_URL}/unified-feed?feedId=${encodeURIComponent(feedId)}&skip=${skip}&take=${take}`;
            if (cursor) url += `&cursor=${encodeURIComponent(cursor)}`;
            if (refresh) url += `&refresh=true`;

            const response = await fetch(url, { credentials: 'include' });
            const data = await response.json().catch(() => ({}));
            if (!response.ok) return rejectWithValue(data.error || data.message || `Failed to fetch feed posts (Status: ${response.status})`);
            
            const rawPosts = data.posts || (Array.isArray(data) ? data : []);
            const posts = rawPosts.map((p: any) => mapAtProtoPostToPost(p));
            
            // Smarter isMore: If we got a cursor, there's definitely more.
            // Otherwise, if the server explicitly tells us hasMore, use that.
            // Fallback: if we received exactly 'take' posts, assume there might be more.
            const isMore = data.cursor ? true : (data.hasMore ?? (rawPosts.length >= take));

            // [NEW] Trigger background interaction hydration without awaiting
            dispatch(hydrateInteractionsAsync(posts) as any);

            return {
                feedId,
                posts,
                isMore,
                cursor: data.cursor || null
            };

        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    },
    {
        condition: ({ feedId, refresh, skip }, { getState }) => {
            const state = getState() as RootState;
            
            // [CRITICAL] Prevent overlapping fetches for the same feedId.
            // This is matched synchronously to prevent the "request storm" seen in fast scroll events.
            if (state.feeds.feedLoading[feedId]) {
                console.log(`feedsSlice: fetchFeedPosts for ${feedId} BLOCKED (already in flight).`);
                return false;
            }

            // [CRITICAL] Prevent pagination past the end of the list.
            if (skip > 0 && state.feeds.feedHasMore[feedId] === false) {
                console.log(`feedsSlice: fetchFeedPosts for ${feedId} BLOCKED (end of feed).`);
                return false;
            }

            // TTL Logic: If not a paginated fetch (skip === 0) and not an explicit refresh,
            // check if we have data that is "fresh" (fetched within the last 60 seconds).
            const lastFetch = state.feeds.feedLastFetch[feedId];
            const hasPosts = state.feeds.feedPosts[feedId]?.length > 0;
            const now = Date.now();
            const TTL_MS = 60000; // 60 seconds

            if (!refresh && skip === 0 && hasPosts && lastFetch && (now - lastFetch < TTL_MS)) {
                console.log(`feedsSlice: fetchFeedPosts for ${feedId} skipped (TTL fresh: ${(now - lastFetch) / 1000}s ago).`);
                return false;
            }

            return true;
        }
    }

);


// Background hydration thunk - replaced with a non-blocking flow via postsSlice
export const hydrateInteractionStatusForFeed = createAsyncThunk<
    { feedId: string; posts: Post[] },
    { feedId: string; posts: Post[] },
    { rejectValue: string }
>(
    'feeds/hydratePosts',
    async ({ feedId, posts }: { feedId: string; posts: Post[] }, { dispatch }) => {
        // [REFAC] Delegate to the global non-blocking thunk
        dispatch((hydrateInteractionsAsync as any)(posts));
        return { feedId, posts };
    }
);

const feedsSlice = createSlice({
    name: 'feeds',
    initialState: getHydratedState(initialState),
    reducers: {
        hydrateForAccount: (state, action: PayloadAction<string>) => {
            const did = action.payload;
            if (!did) return;
            
            state.subscribedFeeds = JSON.parse(localStorage.getItem(getAccountKey('feeds_subscribed', did)) || '[]');
            state.pinnedFeedIds = JSON.parse(localStorage.getItem(getAccountKey('feeds_pinned_ids', did)) || '[]');
            state.lastSubscribedFeedsFetch = Number(localStorage.getItem(getAccountKey('feeds_last_fetch', did)) || '0');
            state.lastFetchDid = did;
            
            localStorage.setItem('feeds_last_did', did);
        },
        setActiveFeed: (state: FeedsState, action: PayloadAction<string | null>) => {
            state.activeFeedId = action.payload;
            if (action.payload) {
                state.activeTab = action.payload;
            }
        },
        setActiveTab: (state: FeedsState, action: PayloadAction<string>) => {
            state.activeTab = action.payload;
            localStorage.setItem('home_active_tab', action.payload);
            if (action.payload === 'following' || action.payload === 'discover') {
                state.activeFeedId = null;
            } else {
                state.activeFeedId = action.payload;
            }
        },
        setPinnedFeedIds: (state: FeedsState, action: PayloadAction<string[]>) => {
            state.pinnedFeedIds = action.payload;
            const did = state.lastFetchDid;
            if (did) {
                localStorage.setItem(getAccountKey('feeds_pinned_ids', did), JSON.stringify(action.payload));
            }
        },
        clearUserFeeds: (state: FeedsState) => {
            state.userFeeds = [];
        },
        clearFeeds: (state: FeedsState) => {
            state.subscribedFeeds = [];
            state.pinnedFeedIds = [];
            state.feedPosts = {};
            state.lastSubscribedFeedsFetch = 0;
            state.lastFetchDid = '';
            localStorage.removeItem('feeds_last_did');
        },
        appendStreamedPost: (state: FeedsState, action: PayloadAction<{ feedId: string; post: Post }>) => {
            const { feedId, post } = action.payload;
            if (!state.feedPosts[feedId]) {
                state.feedPosts[feedId] = [];
            }
            // Avoid duplicates
            if (state.feedPosts[feedId].some(p => matchesPost(p, post))) return;
            
            state.feedPosts[feedId].push(post);
            // Optional: Sort if needed, but streaming usually arrives in order
        },
        setFeedHasMore: (state: FeedsState, action: PayloadAction<{ feedId: string; hasMore: boolean }>) => {
            state.feedHasMore[action.payload.feedId] = action.payload.hasMore;
        },
        setFeedLoading: (state: FeedsState, action: PayloadAction<{ feedId: string; isLoading: boolean }>) => {
            state.feedLoading[action.payload.feedId] = action.payload.isLoading;
        }
    },
    extraReducers: (builder: ActionReducerMapBuilder<FeedsState>) => {
        builder
            .addCase(fetchTrendingFeeds.pending, (state: FeedsState) => {
                if (state.feeds.length === 0) {
                    state.isLoading = true;
                }
            })
            .addCase(fetchTrendingFeeds.fulfilled, (state: FeedsState, action: PayloadAction<Feed[]>) => {
                state.isLoading = false;
                state.trendingFeeds = action.payload;
                
                // Also update general feeds cache
                action.payload.forEach(feed => {
                    const key = feedActionKey(feed);
                    const index = state.feeds.findIndex(f => feedActionKey(f) === key);
                    if (index >= 0) {
                        state.feeds[index] = feed;
                    } else {
                        state.feeds.push(feed);
                    }
                });
            })
            .addCase(fetchTrendingFeeds.rejected, (state: FeedsState, action: any) => {
                state.isLoading = false;
                state.error = action.payload as string;
            })
            .addCase(fetchRecommendedFeeds.fulfilled, (state: FeedsState, action: any) => {
                const { feeds, cursor } = action.payload;
                
                if (!action.meta.arg || !(action.meta.arg as any).cursor) {
                    state.recommendedFeeds = feeds;
                } else {
                    const existingUris = new Set(state.recommendedFeeds.map((f: Feed) => feedActionKey(f)));
                    const newFeeds = feeds.filter((f: Feed) => !existingUris.has(feedActionKey(f)));
                    state.recommendedFeeds = [...state.recommendedFeeds, ...newFeeds];
                }
                
                state.recommendedCursor = cursor;
 
                const recommendedByKey = new Map<string, Feed>();
                feeds.forEach((feed: Feed) => {
                    recommendedByKey.set(feedActionKey(feed), feed);
                });
 
                state.subscribedFeeds.forEach((feed) => {
                    if (!isRemoteMetadataFallback(feed)) return;
                    const preferred = recommendedByKey.get(feedActionKey(feed));
                    if (preferred) {
                        applyVisualMetadata(feed, preferred);
                    }
                });
            })
            .addCase(fetchSubscribedFeeds.pending, (state: FeedsState) => {
                state.isFetchingSubscribed = true;
            })
            .addCase(fetchSubscribedFeeds.fulfilled, (state: FeedsState, action: PayloadAction<Feed[]>) => {
                state.isFetchingSubscribed = false;
                state.lastSubscribedFeedsFetch = Date.now();
                const currentDid = state.lastFetchDid;
 
                const cacheByKey = new Map<string, Feed>();
                [...state.subscribedFeeds, ...state.recommendedFeeds, ...state.searchResults, ...state.feeds].forEach((feed) => {
                    cacheByKey.set(feedActionKey(feed), feed);
                });

                // Guard: If server returned an empty array, but we already have valid cached feeds,
                // do not wipe them out to prevent blank feeds tab on cold-start / token-refresh races.
                if (action.payload.length === 0 && state.subscribedFeeds.length > 0) {
                    console.warn('feedsSlice: Received empty subscribed feeds; preserving existing cached feeds.');
                    return;
                }
 
                state.subscribedFeeds = action.payload.map((incoming) => {
                    const key = feedActionKey(incoming);
                    const incomingCount = incoming.followersCount ?? incoming.subscribersCount ?? incoming.likeCount ?? 0;
                    incoming.followersCount = incomingCount;
                    incoming.subscribersCount = incomingCount;
                    incoming.likeCount = incomingCount;
                    const cached = cacheByKey.get(key);
                    if (!cached) return incoming;
                    if (!isRemoteMetadataFallback(incoming) && incoming.name?.trim()) return incoming;
 
                    const merged = { ...incoming };
                    applyVisualMetadata(merged, cached);
                    return merged;
                });
                state.pinnedFeedIds = action.payload
                    .filter((f: Feed) => f.isPinned)
                    .map((f: Feed) => feedActionKey(f));
 
                if (currentDid) {
                    localStorage.setItem(getAccountKey('feeds_subscribed', currentDid), JSON.stringify(state.subscribedFeeds));
                    localStorage.setItem(getAccountKey('feeds_pinned_ids', currentDid), JSON.stringify(state.pinnedFeedIds));
                    localStorage.setItem(getAccountKey('feeds_last_fetch', currentDid), state.lastSubscribedFeedsFetch.toString());
                    localStorage.setItem('feeds_last_did', currentDid);
                }
            })
            .addCase(fetchSubscribedFeeds.rejected, (state: FeedsState) => {
                state.isFetchingSubscribed = false;
            })
            .addCase(fetchFeedInfo.pending, (state: FeedsState, action) => {
                state.infoLoading[action.meta.arg] = true;
                state.infoError[action.meta.arg] = null;
            })
            .addCase(fetchFeedInfo.fulfilled, (state: FeedsState, action: any) => {
                state.infoLoading[action.meta.arg] = false;
                const incoming = action.payload;
                if (!incoming) return;

                const incomingFollowers = incoming.followersCount ?? incoming.subscribersCount ?? incoming.likeCount ?? 0;
                incoming.followersCount = incomingFollowers;
                incoming.subscribersCount = incomingFollowers;
                incoming.likeCount = incomingFollowers;

                const resolvedKey = feedActionKey(incoming);
                const matches = (f: Feed) => feedsMatchRouteKey(f, action.meta.arg) || feedsMatchRouteKey(f, resolvedKey);

                // Update in subscribedFeeds if present
                const subIndex = state.subscribedFeeds.findIndex(matches);
                if (subIndex >= 0) {
                    state.subscribedFeeds[subIndex] = {
                        ...state.subscribedFeeds[subIndex],
                        ...incoming,
                        isPinned: state.subscribedFeeds[subIndex].isPinned ?? incoming.isPinned,
                        isSubscribed: state.subscribedFeeds[subIndex].isSubscribed ?? incoming.isSubscribed,
                    };
                }

                // Update in feeds general cache
                const index = state.feeds.findIndex(matches);
                if (index >= 0) {
                    state.feeds[index] = incoming;
                } else {
                    state.feeds.push(incoming);
                }

                if (state.searchResults) {
                    const searchIdx = state.searchResults.findIndex(matches);
                    if (searchIdx >= 0) state.searchResults[searchIdx] = { ...state.searchResults[searchIdx], ...incoming };
                }
                const recIdx = state.recommendedFeeds.findIndex(matches);
                if (recIdx >= 0) state.recommendedFeeds[recIdx] = { ...state.recommendedFeeds[recIdx], ...incoming };

                persistSubscribedFeeds(state);
            })
            .addCase(fetchFeedInfo.rejected, (state: FeedsState, action: any) => {
                state.infoLoading[action.meta.arg] = false;
                state.infoError[action.meta.arg] = action.payload;
            })
            .addCase(likeFeed.pending, (state: FeedsState, action) => {
                state.actionLoading[action.meta.arg.feedId] = true;
            })
            .addCase(likeFeed.fulfilled, (state: FeedsState, action: any) => {
                const { feedId } = action.meta.arg;
                state.actionLoading[feedId] = false;
                const { isLiked, likeUri } = action.payload;

                const matches = (f: Feed) => feedsMatchRouteKey(f, feedId) || feedActionKey(f) === feedId || f.id === feedId;
                const updateInList = (list: Feed[]) => {
                    const f = list.find(matches);
                    if (f) {
                        const wasLiked = !!f.isLiked;
                        f.isLiked = isLiked;
                        f.likeUri = likeUri;
                        // Optimistically update the like count (followersCount == likeCount from AT Proto)
                        if (isLiked && !wasLiked) {
                            const newCount = (f.followersCount || f.subscribersCount || f.likeCount || 0) + 1;
                            f.followersCount = newCount;
                            f.subscribersCount = newCount;
                            f.likeCount = newCount;
                        } else if (!isLiked && wasLiked) {
                            const newCount = Math.max(0, (f.followersCount || f.subscribersCount || f.likeCount || 1) - 1);
                            f.followersCount = newCount;
                            f.subscribersCount = newCount;
                            f.likeCount = newCount;
                        }
                    }
                };

                updateInList(state.feeds);
                updateInList(state.subscribedFeeds);
                if (state.searchResults) updateInList(state.searchResults);
                updateInList(state.recommendedFeeds);
                updateInList(state.userFeeds);

                persistSubscribedFeeds(state);
            })
            .addCase(likeFeed.rejected, (state: FeedsState, action: any) => {
                state.actionLoading[action.meta.arg.feedId] = false;
            })
            .addCase(searchFeeds.pending, (state: FeedsState) => {
                state.searchLoading = true;
            })
            .addCase(searchFeeds.fulfilled, (state: FeedsState, action: PayloadAction<Feed[]>) => {
                state.searchLoading = false;
                state.searchResults = action.payload;
                state.hasMoreSearch = action.payload.length === 10;
            })
            .addCase(pinFeed.pending, (state: FeedsState, action) => {
                state.actionLoading[action.meta.arg] = true;
                
                // Optimistic Update
                const feedId = action.meta.arg;
                const matches = (f: Feed) => feedActionKey(f) === feedId || f.id === feedId;
                
                const updateInList = (list: Feed[]) => {
                    const f = list.find(matches);
                    if (f) {
                        f.isPinned = true;
                        f.isSubscribed = true;
                    }
                };

                updateInList(state.feeds);
                updateInList(state.searchResults);
                updateInList(state.recommendedFeeds);
                
                let subFeed = state.subscribedFeeds.find(matches);
                if (subFeed) {
                    subFeed.isPinned = true;
                    subFeed.isSubscribed = true;
                } else {
                    const sourceFeed = state.feeds.find(matches) ||
                        state.searchResults.find(matches) ||
                        state.recommendedFeeds.find(matches);
                    if (sourceFeed) {
                        state.subscribedFeeds.push({ ...sourceFeed, isPinned: true, isSubscribed: true });
                    }
                }

                const canonical = state.subscribedFeeds.find(matches) ||
                    state.feeds.find(matches) ||
                    state.searchResults.find(matches) ||
                    state.recommendedFeeds.find(matches);
                const pinIdToStore = canonical ? feedActionKey(canonical) : feedId;
                if (!state.pinnedFeedIds.includes(pinIdToStore)) {
                    state.pinnedFeedIds.push(pinIdToStore);
                }
                persistSubscribedFeeds(state);
            })
            .addCase(pinFeed.fulfilled, (state: FeedsState, action: any) => {
                const feedId = action.meta.arg;
                state.actionLoading[feedId] = false;
                // Fulfilled state is already handled by pending (optimistic)
                // but we keep consistent state just in case server returned different metadata
            })
            .addCase(pinFeed.rejected, (state: FeedsState, action: any) => {
                state.actionLoading[action.meta.arg] = false;
            })
            // Fetch User Feeds (Actor Feeds)
            .addCase(fetchUserFeeds.pending, (state: FeedsState) => {
                state.userFeedsLoading = true;
                state.error = null;
            })
            .addCase(fetchUserFeeds.fulfilled, (state: FeedsState, action: PayloadAction<Feed[]>) => {
                state.userFeedsLoading = false;
                state.userFeeds = action.payload;
            })
            .addCase(fetchUserFeeds.rejected, (state: FeedsState, action: any) => {
                state.userFeedsLoading = false;
                state.error = action.payload;
            })
            .addCase(unpinFeed.pending, (state: FeedsState, action) => {
                state.actionLoading[action.meta.arg] = true;

                // Optimistic Update
                const feedId = action.meta.arg;
                const matches = (f: Feed) => feedActionKey(f) === feedId || f.id === feedId;
                const updateInList = (list: Feed[]) => {
                    const f = list.find(matches);
                    if (f) {
                        f.isPinned = false;
                    }
                };

                updateInList(state.feeds);
                updateInList(state.searchResults);
                updateInList(state.recommendedFeeds);
                updateInList(state.subscribedFeeds);

                const canonical = state.subscribedFeeds.find(matches);
                const pinKey = canonical ? feedActionKey(canonical) : feedId;
                state.pinnedFeedIds = state.pinnedFeedIds.filter(id => id !== feedId && id !== pinKey);
                persistSubscribedFeeds(state);
            })
            .addCase(unpinFeed.fulfilled, (state: FeedsState, action: any) => {
                const feedId = action.meta.arg;
                state.actionLoading[feedId] = false;
                // Fulfilled state is already handled by pending (optimistic)
            })
            .addCase(unpinFeed.rejected, (state: FeedsState, action: any) => {
                state.actionLoading[action.meta.arg] = false;
            })
            .addCase(saveFeed.pending, (state: FeedsState, action) => {
                state.actionLoading[action.meta.arg] = true;

                // Optimistic Update
                const feedId = action.meta.arg;
                const matches = (f: Feed) => feedActionKey(f) === feedId || f.id === feedId;
                const sourceFeed = state.searchResults.find(matches) ||
                    state.recommendedFeeds.find(matches) ||
                    state.feeds.find(matches);

                if (sourceFeed) {
                    // Update in place if found in results
                    const updateList = (list: Feed[]) => {
                        const f = list.find(matches);
                        if (f) f.isSubscribed = true;
                    };
                    updateList(state.searchResults);
                    updateList(state.recommendedFeeds);
                    updateList(state.feeds);

                    if (!state.subscribedFeeds.find(matches)) {
                        state.subscribedFeeds.push({ ...sourceFeed, isSubscribed: true });
                    }
                    persistSubscribedFeeds(state);
                }
            })
            .addCase(saveFeed.fulfilled, (state: FeedsState, action: any) => {
                const feedId = action.meta.arg;
                state.actionLoading[feedId] = false;
                // Already handled optimistically
            })
            .addCase(saveFeed.rejected, (state: FeedsState, action: any) => {
                state.actionLoading[action.meta.arg] = false;
            })
            .addCase(unsaveFeed.pending, (state: FeedsState, action) => {
                state.actionLoading[action.meta.arg] = true;

                // Optimistic Update
                const feedId = action.meta.arg;
                const matches = (f: Feed) => feedActionKey(f) === feedId || f.id === feedId;
                const findAndUpdate = (list: Feed[]) => {
                    const f = list.find(matches);
                    if (f) {
                        f.isSubscribed = false;
                        f.isPinned = false;
                    }
                };
                findAndUpdate(state.feeds);
                findAndUpdate(state.searchResults);
                findAndUpdate(state.recommendedFeeds);
                
                const canonical = state.subscribedFeeds.find(matches);
                const pinKey = canonical ? feedActionKey(canonical) : feedId;
                state.subscribedFeeds = state.subscribedFeeds.filter(f => !matches(f));
                state.pinnedFeedIds = state.pinnedFeedIds.filter(id => id !== feedId && id !== pinKey);
                persistSubscribedFeeds(state);
            })
            .addCase(unsaveFeed.fulfilled, (state: FeedsState, action: any) => {
                const feedId = action.meta.arg;
                state.actionLoading[feedId] = false;
                // Already handled optimistically
            })
            .addCase(unsaveFeed.rejected, (state: FeedsState, action: any) => {
                state.actionLoading[action.meta.arg] = false;
            })
            .addCase(fetchFeedPosts.pending, (state: FeedsState, action) => {
                const { feedId, skip } = action.meta.arg;
                const existingPosts = state.feedPosts[feedId] || [];
                
                if (skip === 0 && existingPosts.length === 0) {
                    // Only show skeleton on truly fresh load (first time)
                    state.isLoading = true;
                    state.feedPosts[feedId] = [];
                }
                // Always mark per-feed as loading (for pagination spinner in footer)
                state.feedLoading[feedId] = true;
            })
            .addCase(fetchFeedPosts.fulfilled, (state: FeedsState, action: any) => {
                const { feedId, posts, isMore, cursor } = action.payload;
                state.isLoading = false;
                state.feedLoading[feedId] = false;
                const existingPosts = state.feedPosts[feedId] || [];
                if (!state.feedPosts[feedId] || action.meta.arg.skip === 0) {
                    state.feedPosts[feedId] = normalizeFeedPosts(posts || [], []);
                    state.feedLastFetch[feedId] = Date.now();
                } else {
                    state.feedPosts[feedId] = normalizeFeedPosts(posts || [], existingPosts);
                }
                state.feedHasMore[feedId] = isMore !== undefined ? isMore : posts.length > 0;
                state.feedCursors[feedId] = cursor || null;
            })
            .addCase(fetchFeedPosts.rejected, (state: FeedsState, action: any) => {
                const feedId = action.meta.arg.feedId;
                state.isLoading = false;
                state.feedLoading[feedId] = false;
                state.error = action.payload as string;
            })
            .addCase(hydrateInteractionStatusForFeed.fulfilled, (state: FeedsState, action: any) => {
                const { feedId, posts: hydratedPosts } = action.payload;
                const existing = state.feedPosts[feedId];
                if (!existing || !hydratedPosts?.length) return;
                // Build a lookup map from hydrated posts to efficiently patch existing posts
                const hydratedMap = new Map<string, { isLiked?: boolean; isReposted?: boolean; isBookmarked?: boolean }>();
                hydratedPosts.forEach((p: Post) => {
                    if (p.uri) hydratedMap.set(p.uri, { isLiked: p.isLiked, isReposted: p.isReposted, isBookmarked: p.isBookmarked });
                });
                // Apply hydrated status without touching counts or other fields
                state.feedPosts[feedId] = existing.map((p: Post) => {
                    const hydrated = p.uri ? hydratedMap.get(p.uri) : undefined;
                    if (!hydrated) return p;
                    return {
                        ...p,
                        isLiked: hydrated.isLiked ?? p.isLiked,
                        isReposted: hydrated.isReposted ?? p.isReposted,
                        isBookmarked: hydrated.isBookmarked ?? p.isBookmarked,
                    };
                });
            })
            // Handle post deletion - optimistically remove from all feed posts
            .addCase(deletePost.pending, (state: FeedsState, action) => {
                const deletedUri = action.meta.arg;
                const deletedId = deletedUri.includes('/') ? deletedUri.split('/').pop()! : deletedUri;
                
                const isDeletedPost = (p: Post) =>
                    p.uri === deletedUri ||
                    (deletedId && (p.tid === deletedId || p.id === deletedId)) ||
                    (p.uri && p.uri.endsWith('/' + deletedId));
                
                // Remove from all feed posts
                Object.keys(state.feedPosts).forEach(feedId => {
                    state.feedPosts[feedId] = state.feedPosts[feedId].filter((p: Post) => !isDeletedPost(p));
                });
            })
            .addCase(deletePost.fulfilled, (state: FeedsState, action: PayloadAction<string>) => {
                const deletedUri = action.payload;
                const deletedId = deletedUri.includes('/') ? deletedUri.split('/').pop()! : deletedUri;
                
                const isDeletedPost = (p: Post) =>
                    p.uri === deletedUri ||
                    (deletedId && (p.tid === deletedId || p.id === deletedId)) ||
                    (p.uri && p.uri.endsWith('/' + deletedId));
                
                // Ensure removal from all feed posts (in case pending didn't catch it)
                Object.keys(state.feedPosts).forEach(feedId => {
                    state.feedPosts[feedId] = state.feedPosts[feedId].filter((p: Post) => !isDeletedPost(p));
                });
            })
            // Synchronize interactions across feedPosts (Optimistic)
            .addMatcher(
                (action) => action.type.endsWith('/toggleLike/pending') ||
                    action.type.endsWith('/repostPost/pending') ||
                    action.type.endsWith('/toggleBookmark/pending'),
                (state: FeedsState, action: any) => {
                    // toggleLike/repostPost pass { uri } directly; toggleBookmark passes { post }
                    const actionUri = action.meta.arg?.uri || action.meta.arg?.post?.uri;
                    if (!actionUri) return;
                    const type = action.type;

                    Object.keys(state.feedPosts).forEach(feedId => {
                        const posts = state.feedPosts[feedId];
                        const post = posts.find(p => p.uri === actionUri || p.id === actionUri || p.tid === actionUri || (p.uri && p.uri.endsWith('/' + actionUri.split('/').pop()!))); // Handle all formats
                        if (post) {
                            if (type.includes('toggleLike')) {
                                const wasLiked = post.isLiked;
                                post.isLiked = !wasLiked;
                                post.likesCount = wasLiked ? Math.max(0, post.likesCount - 1) : post.likesCount + 1;
                            } else if (type.includes('repostPost')) {
                                const wasReposted = post.isReposted;
                                post.isReposted = !wasReposted;
                                post.repostsCount = wasReposted ? Math.max(0, post.repostsCount - 1) : post.repostsCount + 1;
                            } else if (type.includes('toggleBookmark')) {
                                const wasBookmarked = post.isBookmarked;
                                post.isBookmarked = !wasBookmarked;
                                post.bookmarksCount = wasBookmarked ? Math.max(0, post.bookmarksCount - 1) : post.bookmarksCount + 1;
                            }
                        }
                    });
                }
            )
            // Synchronize interactions across feedPosts (Fulfilled/Final)
            .addMatcher(
                (action) => action.type.endsWith('/fulfilled') && (action.type.includes('toggleLike') || action.type.includes('repostPost') || action.type.includes('toggleBookmark')),
                (state: FeedsState, action: PayloadAction<any>) => {
                    const payload = action.payload;
                    if (!payload || !payload.uri) return;

                    // Update interaction truth is not in this slice, but we sync the posts
                    Object.keys(state.feedPosts).forEach(feedId => {
                        state.feedPosts[feedId].forEach(post => {
                            const updateRecursive = (p: Post) => {
                                if (matchesPost(p, payload)) {
                                    if (payload.isLiked !== undefined) p.isLiked = payload.isLiked;
                                    if (payload.isReposted !== undefined) p.isReposted = payload.isReposted;
                                    if (payload.isBookmarked !== undefined) p.isBookmarked = payload.isBookmarked;
                                    if (payload.likesCount !== undefined) p.likesCount = payload.likesCount;
                                    if (payload.repostsCount !== undefined) p.repostsCount = payload.repostsCount;
                                    
                                    if (payload.likeUri !== undefined) {
                                        if (!p.viewer) p.viewer = {};
                                        p.viewer.like = payload.likeUri;
                                    }
                                    if (payload.repostUri !== undefined) {
                                        if (!p.viewer) p.viewer = {};
                                        p.viewer.repost = payload.repostUri;
                                    }
                                    p.lastUpdated = new Date().toISOString();
                                }
                                if (p.quotePost) updateRecursive(p.quotePost);
                                if (p.parentPost) updateRecursive(p.parentPost);
                            };
                            updateRecursive(post);
                        });
                    });
                }
            )
            // Rollback on Error
            .addMatcher(
                (action) => action.type.endsWith('/toggleLike/rejected') ||
                    action.type.endsWith('/repostPost/rejected') ||
                    action.type.endsWith('/toggleBookmark/rejected'),
                (state: FeedsState, action: any) => {
                    const { uri: actionUri } = action.meta.arg;
                    const type = action.type;

                    Object.keys(state.feedPosts).forEach(feedId => {
                        const posts = state.feedPosts[feedId];
                        const post = posts.find(p => p.uri === actionUri || p.id === actionUri || p.tid === actionUri || (p.uri && p.uri.endsWith('/' + actionUri.split('/').pop()!)));
                        if (post) {
                            // Simple toggle back
                            if (type.includes('toggleLike')) {
                                const wasLiked = post.isLiked;
                                post.isLiked = !wasLiked;
                                post.likesCount = wasLiked ? Math.max(0, post.likesCount - 1) : post.likesCount + 1;
                            } else if (type.includes('repostPost')) {
                                const wasReposted = post.isReposted;
                                post.isReposted = !wasReposted;
                                post.repostsCount = wasReposted ? Math.max(0, post.repostsCount - 1) : post.repostsCount + 1;
                            } else if (type.includes('toggleBookmark')) {
                                const wasBookmarked = post.isBookmarked;
                                post.isBookmarked = !wasBookmarked;
                                post.bookmarksCount = wasBookmarked ? Math.max(0, post.bookmarksCount - 1) : post.bookmarksCount + 1;
                            }
                        }
                    });
                }
            )
            // Synchronize Content Updates
            .addMatcher(
                (action) => action.type.endsWith('/updatePost/fulfilled'),
                (state: FeedsState, action: any) => {
                    const updatedPost = action.payload;
                    if (!updatedPost || !updatedPost.id) return;

                    Object.keys(state.feedPosts).forEach(feedId => {
                        const posts = state.feedPosts[feedId];
                        const index = posts.findIndex(p => p.id === updatedPost.id);
                        if (index !== -1) {
                            posts[index] = { ...posts[index], ...updatedPost };
                        }
                    });
                }
            )
            // Synchronize Real-time SignalR updates (Stats)
            .addMatcher(
                (action) => action.type === 'posts/updatePostStats',
                (state: FeedsState, action: any) => {
                    const { uri: actionUri, likesCount, repostsCount, bookmarksCount, repliesCount, quotesCount, timestamp } = action.payload;
                    if (!actionUri) return;

                    Object.keys(state.feedPosts).forEach(feedId => {
                        const posts = state.feedPosts[feedId];
                        const post = posts.find(p => p.uri === actionUri || p.id === actionUri || p.tid === actionUri || (p.uri && p.uri.endsWith('/' + actionUri.split('/').pop()!)));
                        if (post) {
                            if (likesCount !== undefined) post.likesCount = likesCount;
                            if (repostsCount !== undefined) post.repostsCount = repostsCount;
                            if (bookmarksCount !== undefined) post.bookmarksCount = bookmarksCount;
                            if (repliesCount !== undefined) post.repliesCount = repliesCount;
                            if (quotesCount !== undefined) post.quotesCount = quotesCount;
                            post.lastUpdated = timestamp || new Date().toISOString();
                        }
                    });
                }
            )
            .addMatcher(
                (action) => action.type === 'posts/fetchPostById/fulfilled',
                (state: FeedsState, action: any) => {
                    const detailedPost = action.payload;
                    if (!detailedPost) return;

                    const normalizedPost = mapAtProtoPostToPost(detailedPost);
                    const detailKey = getPostIdentityKey(normalizedPost);
                    if (!detailKey) return;

                    Object.keys(state.feedPosts).forEach(feedId => {
                        state.feedPosts[feedId] = state.feedPosts[feedId].map((post) => {
                            const key = getPostIdentityKey(post);
                            if (key !== detailKey) return post;
                            return mergePostSnapshot(post, normalizedPost);
                        });
                    });
                }
            )
            // Synchronize Real-time SignalR updates (User Status)
            .addMatcher(
                (action) => action.type === 'posts/updateUserPostStatus',
                (state: FeedsState, action: any) => {
                    const { uri: actionUri, isLiked, isReposted, isBookmarked } = action.payload;
                    if (!actionUri) return;

                    Object.keys(state.feedPosts).forEach(feedId => {
                        const posts = state.feedPosts[feedId];
                        const post = posts.find(p => p.uri === actionUri || p.id === actionUri || p.tid === actionUri || (p.uri && p.uri.endsWith('/' + actionUri.split('/').pop()!)));
                        if (post) {
                            if (isLiked !== undefined) post.isLiked = isLiked;
                            if (isReposted !== undefined) post.isReposted = isReposted;
                            if (isBookmarked !== undefined) post.isBookmarked = isBookmarked;
                            post.lastUpdated = new Date().toISOString();
                        }
                    });
                }
            )
            .addMatcher(
                (action) => action.type === 'auth/logout' || action.type === 'auth/setAuth' || 
                           (action.type === 'auth/api/executeMutation/fulfilled' && action.meta?.arg?.endpointName === 'switchAccount'),
                (state: FeedsState, action: any) => {
                    const type = action.type;
                    const payload = action.payload;
                    const isLogout = type === 'auth/logout';

                    // Reset current state ONLY if the account DID has changed
                    // This prevents "No posts yet" empty state during normal session re-syncs
                    const did = payload?.user?.did;
                    const accountSwitched = did && state.lastFetchDid && did !== state.lastFetchDid;
                    
                    if (isLogout || accountSwitched) {
                        state.subscribedFeeds = [];
                        state.pinnedFeedIds = [];
                        state.feedPosts = {};
                        state.feedLastFetch = {};
                        state.feedCursors = {};
                        state.lastSubscribedFeedsFetch = 0;
                    }

                    if (isLogout) {
                        state.lastFetchDid = '';
                        localStorage.removeItem('feeds_last_did');
                        return;
                    }

                    // For login/switch, perform immediate hydration if we have a DID
                    if (did) {
                        state.lastFetchDid = did;

                        state.subscribedFeeds = JSON.parse(localStorage.getItem(getAccountKey('feeds_subscribed', did)) || '[]');
                        state.pinnedFeedIds = JSON.parse(localStorage.getItem(getAccountKey('feeds_pinned_ids', did)) || '[]');
                        state.lastSubscribedFeedsFetch = Number(localStorage.getItem(getAccountKey('feeds_last_fetch', did)) || '0');
                        localStorage.setItem('feeds_last_did', did);
                    }
                }
            );
    }
});

export const { setActiveFeed, setActiveTab, setPinnedFeedIds, clearUserFeeds, clearFeeds, hydrateForAccount } = feedsSlice.actions;
export default feedsSlice.reducer;

