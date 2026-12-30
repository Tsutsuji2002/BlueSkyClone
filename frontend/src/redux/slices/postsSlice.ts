import { createSlice, createAsyncThunk, PayloadAction } from '@reduxjs/toolkit';
import { PostsState, Post } from '../../types';
import { matchesPost } from '../../utils/postUtils';
import { API_BASE_URL } from '../../constants';
import { mapAtProtoPostToPost } from '../../utils/postMapper';
import {
    fetchInteractionStatuses,
    fetchLocalInteractionStatuses,
    fetchRemoteViewerStates,
    updateCachedInteractionStatus,
    InteractionStatus
} from '../../utils/postHydrator';
import { showToast } from './toastSlice';

const initialState: PostsState = {
    posts: [],
    threadPosts: [], // Dedicated array for thread views to prevent pollution
    discoverPosts: [],
    trendingPosts: [],
    bookmarkedPosts: [],
    searchPostsByTab: {},
    searchHasMoreByTab: {},
    searchFetchedByTab: {},
    isLoading: false,
    isThreadLoading: false,
    isRepliesLoading: false,
    timelineLoading: false,
    discoverLoading: false,
    bookmarkedLoading: false,
    bookmarkedFetched: false,
    error: null,
    bookmarkedError: null,
    threadError: null,
    hasMore: true,
    discoverHasMore: true,
    actionLoading: {},
    lastTimelineFetch: 0,
    lastDiscoverFetch: 0,
    cursor: null,
    discoverCursor: null,
    lastUserPostsFetch: 0,
    lastUserPostsUserId: null,
    lastUserPostsType: null,
    interactionTruth: {},
};

const normalizeIdentifier = (value?: string | null): string => {
    if (!value) return '';
    return value.trim().replace(/^@/, '').toLowerCase();
};

const identifiersForUser = (user?: any): string[] => {
    if (!user) return [];
    return [
        normalizeIdentifier(user.id),
        normalizeIdentifier(user.did),
        normalizeIdentifier(user.handle),
        normalizeIdentifier(user.username),
    ].filter(Boolean);
};

const userMatchesIdentifier = (user: any, identifier: string): boolean => {
    const normalizedIdentifier = normalizeIdentifier(identifier);
    if (!normalizedIdentifier) return false;
    return identifiersForUser(user).includes(normalizedIdentifier);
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

const applyFollowStateToPosts = (posts: Post[], identifier: string, isFollowing: boolean, followUri?: string) => {
    posts.forEach((post) => {
        if (userMatchesIdentifier(post.author, identifier)) {
            post.author = {
                ...post.author,
                isFollowing,
                followingReference: isFollowing ? followUri : undefined,
            };
        }

        if (post.repostedBy && userMatchesIdentifier(post.repostedBy, identifier)) {
            post.repostedBy = {
                ...post.repostedBy,
                isFollowing,
                followingReference: isFollowing ? followUri : undefined,
            };
        }
    });
};
const getPostIdentityKey = (post?: Partial<Post> | null): string => {
    if (!post) return '';

    // Prioritize canonical URI
    if (post.author?.did && post.tid) return `uri:at://${post.author.did}/app.bsky.feed.post/${post.tid}`.toLowerCase();

    if (post.uri) return `uri:${post.uri.toLowerCase()}`;
    if (post.tid) return `tid:${post.tid.toLowerCase()}`;
    if (post.id) return `id:${post.id.toLowerCase()}`;
    if (post.cid) return `cid:${post.cid}`;
    return '';
};

const dedupePostsByIdentity = (posts: Post[]): Post[] => {
    const seen = new Set<string>();
    const deduped: Post[] = [];

    posts.forEach((post) => {
        const key = getPostIdentityKey(post);
        if (!key) {
            deduped.push(post);
            return;
        }
        if (!seen.has(key)) {
            seen.add(key);
            deduped.push(post);
        }
    });

    return deduped;
};


const updateInteractionTruth = (state: PostsState, post: Post, authoritative = false) => {
    if (!post) return;

    // 1. Identify all potential keys for this post
    const keys = new Set<string>();
    if (post.uri) {
        keys.add(post.uri.toLowerCase());
        if (post.uri.startsWith('at://')) {
            const uriRkey = post.uri.split('/').pop();
            if (uriRkey) keys.add(uriRkey.toLowerCase());
        }
    }
    if (post.id) keys.add(post.id.toLowerCase());
    if (post.tid) keys.add(post.tid.toLowerCase());

    // Canonical DID-based URI
    const canonicalUri = (post.author?.did && post.tid)
        ? `at://${post.author.did}/app.bsky.feed.post/${post.tid}`.toLowerCase()
        : null;
    if (canonicalUri) keys.add(canonicalUri);

    // 2. Find existing truth object if it exists under any of these keys
    let existing: Partial<Post> | undefined;
    const keysArray = Array.from(keys);
    for (const key of keysArray) {
        if (state.interactionTruth[key]) {
            existing = state.interactionTruth[key];
            break;
        }
    }

    if (!existing) {
        // Create new truth object
        existing = {
            isLiked: post.isLiked,
            isReposted: post.isReposted,
            isBookmarked: post.isBookmarked,
            likesCount: post.likesCount,
            repostsCount: post.repostsCount,
            bookmarksCount: post.bookmarksCount,
            repliesCount: post.repliesCount,
            quotesCount: post.quotesCount,
            replyRestriction: post.replyRestriction,
            allowQuotes: post.allowQuotes,
            isPinned: post.isPinned,
            viewer: post.viewer,
        };
    } else {
        // Update existing truth object with fresher data if available
        if (post.likesCount !== undefined && (post.likesCount ?? 0) > (existing.likesCount ?? 0)) existing.likesCount = post.likesCount;
        if (post.repostsCount !== undefined && (post.repostsCount ?? 0) > (existing.repostsCount ?? 0)) existing.repostsCount = post.repostsCount;
        if (post.repliesCount !== undefined && (post.repliesCount ?? 0) > (existing.repliesCount ?? 0)) existing.repliesCount = post.repliesCount;
        if (post.quotesCount !== undefined && (post.quotesCount ?? 0) > (existing.quotesCount ?? 0)) existing.quotesCount = post.quotesCount;
        if (authoritative) {
            if (post.bookmarksCount !== undefined) existing.bookmarksCount = post.bookmarksCount;
            if (post.isLiked !== undefined) existing.isLiked = post.isLiked;
            if (post.isReposted !== undefined) existing.isReposted = post.isReposted;
            if (post.isBookmarked !== undefined) existing.isBookmarked = post.isBookmarked;
        } else {
            if (post.bookmarksCount !== undefined && (post.bookmarksCount ?? 0) > (existing.bookmarksCount ?? 0)) existing.bookmarksCount = post.bookmarksCount;
            // Non-authoritative seeds (raw feeds/streams/remote viewer-state) must never downgrade confirmed true states
            if (post.isLiked) existing.isLiked = true;
            if (post.isReposted) existing.isReposted = true;
            if (post.isBookmarked) existing.isBookmarked = true;
        }

        // Update interaction settings
        if (post.replyRestriction !== undefined) existing.replyRestriction = post.replyRestriction;
        if (post.allowQuotes !== undefined) existing.allowQuotes = post.allowQuotes;
        if (post.isPinned !== undefined) existing.isPinned = post.isPinned;

        // Propagate edit updates across every mounted PostCard/PostDetailPage immediately
        if (post.editedAt !== undefined) {
            existing.editedAt = post.editedAt;
            if (post.content !== undefined) existing.content = post.content;
            if (post.facets !== undefined) existing.facets = post.facets;
            if (post.cid !== undefined) existing.cid = post.cid;
            if (post.labels !== undefined) existing.labels = post.labels;
        }

        if (post.viewer) {
            existing.viewer = {
                ...existing.viewer,
                ...post.viewer,
                like: post.viewer.like || existing.viewer?.like,
                repost: post.viewer.repost || existing.viewer?.repost,
            };
        }
    }

    // 3. Map all keys to the same truth object reference
    keysArray.forEach(key => {
        state.interactionTruth[key] = existing!;
    });
};

const recursivelyUpdatePost = (post: Post, actionUri: string, updateFn: (p: Post) => void, state?: PostsState) => {
    if (matchesPost(post, actionUri)) {
        updateFn(post);
        if (state) updateInteractionTruth(state, post);
    }
    if (post.parentPost) recursivelyUpdatePost(post.parentPost, actionUri, updateFn, state);
    if (post.quotePost) recursivelyUpdatePost(post.quotePost, actionUri, updateFn, state);
};

const syncPostsWithTruth = (state: PostsState, posts: Post[]) => {
    posts.forEach(post => {
        updateInteractionTruth(state, post);
        if (post.parentPost) syncPostsWithTruth(state, [post.parentPost]);
        if (post.quotePost) syncPostsWithTruth(state, [post.quotePost]);
    });
};



export const fetchTimeline = createAsyncThunk(
    'posts/fetchTimeline',
    async ({ skip = 0, take = 20, refresh = false }: { skip?: number; take?: number; cursor?: string; refresh?: boolean } = {}, { rejectWithValue, dispatch }) => {
        try {
            const url = new URL(`${API_BASE_URL}/posts/timeline`);
            url.searchParams.set('skip', String(skip));
            url.searchParams.set('take', String(take));
            if (refresh) url.searchParams.set('refresh', 'true');

            const response = await fetch(url.toString(), {
                credentials: 'include'
            });
            if (!response.ok) return rejectWithValue('Failed to fetch timeline');
            const rawPosts = await response.json();
            const posts = rawPosts.map((p: any) => mapAtProtoPostToPost(p));
            if (posts.length > 0) {
                dispatch(hydrateInteractionsAsync(posts) as any);
            }

            return { posts, skip, cursor: null };
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

/**
 * [NEW] Progressive Timeline Streaming
 */
export const fetchTimelineStreaming = (
    { skip = 0, take = 30, refresh = false }: { skip?: number; take?: number; refresh?: boolean } = {},
    onPostReceived: (post: Post) => void,
    onComplete: (cursor: string | null) => void,
    onError: (err: any) => void
) => async (dispatch: any) => {
    try {
        const url = new URL(`${API_BASE_URL}/unified-feed`);
        url.searchParams.set('feedId', 'home');
        url.searchParams.set('skip', String(skip));
        url.searchParams.set('take', String(take));
        url.searchParams.set('stream', 'true');
        if (refresh) url.searchParams.set('refresh', 'true');

        const response = await fetch(url.toString(), { credentials: 'include' });
        if (!response.ok) throw new Error(`Timeline stream failed: ${response.status}`);

        const reader = response.body?.getReader();
        if (!reader) throw new Error('Response body is null');

        const decoder = new TextDecoder();
        let buffer = '';
        let pendingHydration: Post[] = [];

        const flushHydration = () => {
            if (pendingHydration.length === 0) return;
            const batch = pendingHydration;
            pendingHydration = [];
            dispatch(hydrateInteractionsAsync(batch) as any);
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
                    const mapped = mapAtProtoPostToPost(postData);
                    onPostReceived(mapped);
                    dispatch(seedInteractionTruth([mapped]));
                    pendingHydration.push(mapped);
                    if (pendingHydration.length >= 10) {
                        flushHydration();
                    }
                } catch (e) {
                    console.warn('[postsSlice] Timeline stream parse error:', e);
                }
            }
        }
        flushHydration();
        onComplete(null);
    } catch (e: any) {
        console.error('[postsSlice] fetchTimelineStreaming failed:', e);
        onError(e);
    }
};


export const fetchUserPosts = createAsyncThunk(
    'posts/fetchUserPosts',
    async ({ userId, type, take = 20, skip = 0, cursor, refresh = false }: { userId: string; type?: string; take?: number; skip?: number; cursor?: string; refresh?: boolean }, { rejectWithValue }) => {
        try {
            const params = new URLSearchParams({ take: String(take), skip: String(skip) });
            if (type) params.set('type', type);
            if (cursor) params.set('cursor', cursor);
            if (refresh) params.set('refresh', 'true');

            const response = await fetch(
                `${API_BASE_URL}/posts/user/${userId}?${params}`,
                { credentials: 'include' }
            );
            if (!response.ok) return rejectWithValue('Failed to fetch user posts');
            const data = await response.json();
            const rawPosts: any[] = Array.isArray(data) ? data : (data.posts || []);
            const posts = rawPosts.map((p: any) => mapAtProtoPostToPost(p));

            const cursorVal = data.cursor || null;

            return { posts, userId, cursor: cursorVal, type };
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

/**
 * [NEW] Progressive Author Feed Streaming
 * This thunk handles the NDJSON stream from the backend and calls a callback
 * for each post received, while also seeding interaction truth for UI consistency.
 */
export const fetchUserPostsStreaming = (
    { userId, type, limit = 30, cursor, includePins = true }: { userId: string; type?: string; limit?: number; cursor?: string | null; includePins?: boolean },
    onPostReceived: (post: Post) => void,
    onComplete: (nextCursor: string | null) => void,
    onError: (err: any) => void
) => async (dispatch: any) => {
    try {
        const params = new URLSearchParams();
        params.set('take', String(limit));
        params.set('stream', 'true');
        if (type) params.set('type', type);
        if (cursor) params.set('cursor', cursor);
        if (includePins) params.set('includePins', 'true');

        const response = await fetch(`${API_BASE_URL}/posts/user/${userId}?${params.toString()}`, {
            credentials: 'include'
        });

        if (!response.ok) {
            const errData = await response.text();
            throw new Error(errData || `Failed to fetch stream: ${response.status}`);
        }

        const reader = response.body?.getReader();
        if (!reader) throw new Error('Response body is null');

        const decoder = new TextDecoder();
        let buffer = '';
        let nextCursor: string | null = null;
        let pendingHydration: Post[] = [];

        const flushHydration = () => {
            if (pendingHydration.length === 0) return;
            const batch = pendingHydration;
            pendingHydration = [];
            dispatch(hydrateInteractionsAsync(batch) as any);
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
                    const parsed = JSON.parse(line);
                    // Detect cursor sentinel from backend
                    if (parsed.__cursor__) {
                        nextCursor = parsed.__cursor__;
                        continue;
                    }
                    const mapped = mapAtProtoPostToPost(parsed);
                    onPostReceived(mapped);
                    // Ensure the post is seeded in global interaction truth for consistent Like/Repost behavior
                    dispatch(seedInteractionTruth([mapped]));
                    pendingHydration.push(mapped);
                    if (pendingHydration.length >= 10) {
                        flushHydration();
                    }
                } catch (e) {
                    console.warn('[postsSlice] Error parsing NDJSON line:', e);
                }
            }
        }
        flushHydration();

        onComplete(nextCursor);
    } catch (e: any) {
        console.error('[postsSlice] fetchUserPostsStreaming failed:', e);
        onError(e);
    }
};





// updatePost removed as AT Protocol usually handles updates by deleting and re-creating or specific field updates in some CMS, but not the standard post flow.

export const updatePost = createAsyncThunk(
    'posts/updatePost',
    async ({ id, content, mediaFiles, videoFile, linkPreview, gifUrl, existingMediaIdsToKeep, labels, quotePostId, altTexts }: { id: string; content: string; mediaFiles?: File[]; videoFile?: File; linkPreview?: any; gifUrl?: string; existingMediaIdsToKeep?: string[]; labels?: string[]; quotePostId?: string; altTexts?: string[] }, { rejectWithValue }) => {
        try {
            const formData = new FormData();
            formData.append('Content', content);
            if (mediaFiles) {
                mediaFiles.forEach(f => formData.append('Images', f));
            }
            if (existingMediaIdsToKeep && existingMediaIdsToKeep.length > 0) {
                existingMediaIdsToKeep.forEach(id => formData.append('ExistingMediaIdsToKeep', id));
            }
            if (altTexts && altTexts.length > 0) {
                altTexts.forEach(alt => formData.append('AltTexts', alt ?? ''));
            }
            if (videoFile) {
                formData.append('Video', videoFile);
            }
            if (linkPreview) {
                if (linkPreview.url) formData.append('LinkPreviewUrl', linkPreview.url);
                if (linkPreview.title) formData.append('LinkPreviewTitle', linkPreview.title);
                if (linkPreview.description) formData.append('LinkPreviewDescription', linkPreview.description);
                if (linkPreview.image) formData.append('LinkPreviewImage', linkPreview.image);
                if (linkPreview.domain) formData.append('LinkPreviewDomain', linkPreview.domain);
            }
            if (gifUrl) {
                formData.append('GifUrl', gifUrl);
            }
            if (labels && labels.length > 0) {
                labels.forEach(l => formData.append('Labels', l));
            }
            if (quotePostId) {
                formData.append('QuotePostId', quotePostId);
            }

            const response = await fetch(`${API_BASE_URL}/posts/${id}`, {
                method: 'PUT',
                credentials: 'include',
                body: formData
            });

            if (!response.ok) {
                const err = await response.json();
                return rejectWithValue(err.message || 'Failed to update post');
            }

            return await response.json() as Post;
        } catch (error: any) {
            return rejectWithValue(error.message || 'Failed to update post');
        }
    }
);

export const createPost = createAsyncThunk(
    'posts/createPost',
    async (postData: {
        content: string;
        replyTo?: any;
        mediaFiles?: File[];
        videoFile?: File;
        linkPreview?: any;
        gifUrl?: string;
        replyToPostId?: string;
        rootPostId?: string;
        quotePostId?: string;
        labels?: string[];
        replyRestriction?: string;
        allowQuotes?: boolean;
    }, { rejectWithValue, getState }) => {
        try {
            const state = getState() as any;
            const user = state.auth.user;
            const formData = new FormData();
            formData.append('Content', postData.content);
            if (postData.replyToPostId) formData.append('ReplyToPostId', postData.replyToPostId);
            if (postData.rootPostId) formData.append('RootPostId', postData.rootPostId);
            if (postData.mediaFiles) {
                postData.mediaFiles.forEach(f => formData.append('Images', f));
            }
            if (postData.videoFile) {
                formData.append('Video', postData.videoFile);
            }
            if (postData.linkPreview) {
                if (postData.linkPreview.url) formData.append('LinkPreviewUrl', postData.linkPreview.url);
                if (postData.linkPreview.title) formData.append('LinkPreviewTitle', postData.linkPreview.title);
                if (postData.linkPreview.description) formData.append('LinkPreviewDescription', postData.linkPreview.description);
                if (postData.linkPreview.image) formData.append('LinkPreviewImage', postData.linkPreview.image);
                if (postData.linkPreview.domain) formData.append('LinkPreviewDomain', postData.linkPreview.domain);
            }
            if (postData.gifUrl) {
                formData.append('GifUrl', postData.gifUrl);
            }
            if (postData.labels && postData.labels.length > 0) {
                postData.labels.forEach(l => formData.append('Labels', l));
            }
            if (postData.quotePostId) {
                formData.append('QuotePostId', postData.quotePostId);
            }
            if (postData.replyRestriction) {
                formData.append('ReplyRestriction', postData.replyRestriction);
            }
            if (postData.allowQuotes !== undefined) {
                formData.append('AllowQuotes', String(postData.allowQuotes));
            }

            // Use AbortController for custom timeout (300 seconds / 5 minutes for large video/image uploads)
            const controller = new AbortController();
            const timeoutId = setTimeout(() => controller.abort(), 300000);

            try {
                const response = await fetch(`${API_BASE_URL}/posts`, {
                    method: 'POST',
                    credentials: 'include',
                    body: formData,
                    signal: controller.signal
                });

                clearTimeout(timeoutId);

                if (!response.ok) {
                    const err = await response.json();
                    return rejectWithValue(err.message || 'Failed to create post');
                }

                return await response.json() as Post;
            } catch (fetchError: any) {
                clearTimeout(timeoutId);
                if (fetchError.name === 'AbortError') {
                    return rejectWithValue('Post creation timed out. The image may be too large or complex to process.');
                }
                throw fetchError;
            }
        } catch (error: any) {
            return rejectWithValue(error.message || 'Failed to create post');
        }
    }
);

export const hydrateInteractionsAsync = createAsyncThunk(
    'posts/hydrateInteractions',
    async (posts: Post[], { dispatch, getState }) => {
        if (!posts.length) return [];

        const collectUris = (post?: Post | null, set: Set<string> = new Set(), seen: Set<string> = new Set()): Set<string> => {
            if (!post || !post.uri || seen.has(post.uri)) return set;
            seen.add(post.uri);
            set.add(post.uri);
            collectUris(post.parentPost, set, seen);
            collectUris(post.quotePost, set, seen);
            return set;
        };

        const uriSet = new Set<string>();
        posts.forEach(post => collectUris(post, uriSet));
        const uris = Array.from(uriSet);

        if (uris.length === 0) return [];

        try {
            // Fire local DB check and remote AppView check concurrently,
            // dispatching local DB status (bookmarks, local likes/reposts) immediately without
            // waiting for remote AppView HTTP requests.
            const localPromise = fetchLocalInteractionStatuses(uris).then((localStatuses) => {
                if (localStatuses.length > 0) {
                    dispatch(applyLocalInteractionStatuses(localStatuses));
                }
                return localStatuses;
            });

            const remotePromise = fetchRemoteViewerStates(uris).then((remoteStatuses) => {
                if (remoteStatuses.length > 0) {
                    dispatch(applyRemoteViewerStates(remoteStatuses));
                }
                return remoteStatuses;
            });

            const [localStatuses] = await Promise.all([localPromise, remotePromise]);
            return localStatuses;
        } catch (error) {
            console.error('[postsSlice] Failed background interaction hydration:', error);
            throw error;
        }
    }
);

export const toggleLike = createAsyncThunk(
    'posts/toggleLike',
    async ({ uri, cid, isLiked, likeUri, currentLikesCount }: { uri: string; cid: string; isLiked: boolean; likeUri?: string; currentLikesCount?: number }, { rejectWithValue, dispatch }) => {
        try {
            const postId = uri.includes('/') ? uri.split('/').pop()! : uri;
            const params = new URLSearchParams();
            if (uri.startsWith('at://')) params.set('uri', uri);
            params.set('isLiked', String(isLiked));
            if (likeUri) params.set('likeUri', likeUri);
            const queryString = params.toString() ? `?${params.toString()}` : '';
            const response = await fetch(`${API_BASE_URL}/posts/${postId}/like${queryString}`, {
                method: 'POST',
                credentials: 'include'
            });
            if (!response.ok) {
                const errorData = await response.text();
                (dispatch as any)(showToast({ message: isLiked ? 'Failed to unlike post' : 'Failed to like post', type: 'error' }));
                return rejectWithValue(`Failed to toggle like: ${errorData || response.statusText}`);
            }
            const data = await response.json();
            updateCachedInteractionStatus(uri, { isLiked: data.isLiked, likeUri: data.likeUri });
            return { uri, isLiked: data.isLiked, likeUri: data.likeUri };
        } catch (error: any) {
            (dispatch as any)(showToast({ message: 'Failed to like post', type: 'error' }));
            return rejectWithValue(error.message);
        }
    }
);

export const repostPost = createAsyncThunk(
    'posts/repost',
    async ({ uri, cid, isReposted, repostUri, currentRepostsCount }: { uri: string; cid: string; isReposted: boolean; repostUri?: string; currentRepostsCount?: number }, { rejectWithValue, dispatch }) => {
        try {
            const postId = uri.includes('/') ? uri.split('/').pop()! : uri;
            const params = new URLSearchParams();
            if (uri.startsWith('at://')) params.set('uri', uri);
            params.set('isReposted', String(isReposted));
            if (repostUri) params.set('repostUri', repostUri);
            const queryString = params.toString() ? `?${params.toString()}` : '';
            const response = await fetch(`${API_BASE_URL}/posts/${postId}/repost${queryString}`, {
                method: 'POST',
                credentials: 'include'
            });
            if (!response.ok) {
                (dispatch as any)(showToast({ message: isReposted ? 'Failed to undo repost' : 'Failed to repost', type: 'error' }));
                return rejectWithValue('Failed to toggle repost');
            }
            const data = await response.json();
            updateCachedInteractionStatus(uri, { isReposted: data.isReposted, repostUri: data.repostUri });
            return { uri, isReposted: data.isReposted, repostUri: data.repostUri };
        } catch (error: any) {
            (dispatch as any)(showToast({ message: 'Failed to repost', type: 'error' }));
            return rejectWithValue(error.message);
        }
    }
);

export const deletePost = createAsyncThunk(
    'posts/delete',
    async (postUri: string, { rejectWithValue }) => {
        try {
            // Extract GUID from URI
            const postId = postUri.includes('/') ? postUri.split('/').pop()! : postUri;
            const response = await fetch(`${API_BASE_URL}/posts/${postId}?uri=${encodeURIComponent(postUri)}`, {
                method: 'DELETE',
                credentials: 'include'
            });
            if (!response.ok) return rejectWithValue('Failed to delete post');
            return postUri;
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const updateInteractionSettings = createAsyncThunk(
    'posts/updateInteractionSettings',
    async ({ postUri, replyRestriction, allowQuotes }: { postUri: string, replyRestriction: string, allowQuotes: boolean }, { rejectWithValue }) => {
        try {
            const postId = postUri.includes('/') ? postUri.split('/').pop()! : postUri;
            const response = await fetch(`${API_BASE_URL}/posts/${postId}/interaction-settings`, {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json'
                },
                credentials: 'include',
                body: JSON.stringify({ replyRestriction, allowQuotes })
            });
            if (!response.ok) return rejectWithValue('Failed to update interaction settings');
            const post = await response.json();
            return { postUri, replyRestriction: post.replyRestriction, allowQuotes: post.allowQuotes };
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const fetchPostsByTag = createAsyncThunk(
    'posts/fetchByTag',
    async ({ tag, take = 20, skip = 0 }: { tag: string; take?: number; skip?: number; cursor?: string }, { rejectWithValue, dispatch }) => {
        try {
            const response = await fetch(
                `${API_BASE_URL}/posts/tag/${encodeURIComponent(tag)}?take=${take}&skip=${skip}`,
                { credentials: 'include' }
            );
            if (!response.ok) return rejectWithValue('Failed to fetch posts by tag');
            const rawPosts = await response.json();
            const posts = rawPosts.map((p: any) => mapAtProtoPostToPost(p));
            if (posts.length > 0) dispatch(hydrateInteractionsAsync(posts) as any);
            return { posts, cursor: null };
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const fetchPostsSearch = createAsyncThunk(
    'posts/fetchSearch',
    async ({ query, skip = 0, take = 20, author, since, until, lang, domain, sort, hasImages, hasVideo, hasLinks }: { query: string; skip?: number; take?: number; cursor?: string; tab?: string; author?: string; since?: string; until?: string; lang?: string; domain?: string; sort?: string; hasImages?: boolean; hasVideo?: boolean; hasLinks?: boolean }, { rejectWithValue, dispatch }) => {
        try {
            const params = new URLSearchParams();
            params.set('q', query);
            params.set('skip', String(skip));
            params.set('take', String(take));
            if (author) params.set('author', author);
            if (since) params.set('since', since);
            if (until) params.set('until', until);
            if (lang) params.set('lang', lang);
            if (domain) params.set('domain', domain);
            if (sort) params.set('sort', sort);
            if (hasImages) params.set('hasImages', 'true');
            if (hasVideo) params.set('hasVideo', 'true');
            if (hasLinks) params.set('hasLinks', 'true');

            const response = await fetch(
                `${API_BASE_URL}/search/posts?${params.toString()}`,
                { credentials: 'include' }
            );
            if (!response.ok) return rejectWithValue('Failed to search posts');
            const rawPosts = await response.json();
            const posts = rawPosts.map((p: any) => mapAtProtoPostToPost(p));
            if (posts.length > 0) dispatch(hydrateInteractionsAsync(posts) as any);

            return { posts, cursor: null };
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const fetchPostById = createAsyncThunk(
    'posts/fetchPostById',
    async (args: string | { uri: string; handle?: string; take?: number }, { rejectWithValue }) => {
        try {
            const uri = typeof args === 'string' ? args : args.uri;
            const handle = typeof args === 'object' ? args.handle : undefined;
            const take = typeof args === 'object' && args.take !== undefined ? args.take : 20;

            // uri may be a full AT URI or just a GUID or a TID
            const postId = uri.includes('/') ? uri.split('/').pop()! : uri;

            // Check if it's a GUID
            const isGuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(postId);

            let endpoint: string;
            // Use query-based routing to avoid path-segment encoding issues with slashes/colons
            if (uri.startsWith('at://') || isGuid) {
                endpoint = `${API_BASE_URL}/posts/details?uri=${encodeURIComponent(uri)}&take=${take}`;
            } else if (handle && handle !== 'local') {
                const fullUri = `at://${handle}/app.bsky.feed.post/${postId}`;
                const baseUrl = API_BASE_URL.replace(/\/api$/, '');
                endpoint = `${baseUrl}/xrpc/app.bsky.feed.getPostThread?uri=${encodeURIComponent(fullUri)}`;
            } else {
                endpoint = `${API_BASE_URL}/posts/tid/${postId}?take=${take}`;
            }

            const response = await fetch(
                endpoint,
                {
                    credentials: 'include',
                    cache: 'no-store'
                }
            );
            if (!response.ok) return rejectWithValue('Failed to fetch post');

            const data = await response.json();

            // Handle XRPC getPostThread response (thread structure)
            if (data && data.thread) {
                const postsMap = new Map<string, Post>();

                const extractPosts = (node: any) => {
                    if (!node) return;

                    if (node.post) {
                        const mapped = mapAtProtoPostToPost(node.post);
                        if (mapped.uri) {
                            // If we already have this post, merge fields if necessary, otherwise set it
                            if (postsMap.has(mapped.uri)) {
                                postsMap.set(mapped.uri, { ...postsMap.get(mapped.uri)!, ...mapped });
                            } else {
                                postsMap.set(mapped.uri, mapped);
                            }
                        }
                    }

                    if (node.parent) {
                        // parent can be a threadViewPost, notFoundPost, or blockedPost
                        if (node.parent.post) {
                            extractPosts(node.parent);
                        } else if (node.parent.uri) {
                            // Handle cases where parent is not found/blocked but has a URI
                            const mapped = mapAtProtoPostToPost(node.parent);
                            if (mapped.uri && !postsMap.has(mapped.uri)) {
                                postsMap.set(mapped.uri, mapped);
                            }
                        }
                    }

                    if (node.replies && Array.isArray(node.replies)) {
                        node.replies.forEach((r: any) => extractPosts(r));
                    }
                };

                extractPosts(data.thread);
                extractPosts(data.thread);
                const posts = Array.from(postsMap.values());

                // Set initial flags from bsky viewer if available
                posts.forEach(p => {
                    if (p.viewer) {
                        p.isLiked = !!p.viewer.like;
                        p.isReposted = !!p.viewer.repost;
                    }
                });

                return posts;
            }

            const mappedPosts = Array.isArray(data) ? data.map((p: any) => mapAtProtoPostToPost(p)) : [mapAtProtoPostToPost(data)];

            mappedPosts.forEach(p => {
                if (p.viewer) {
                    p.isLiked = !!p.viewer.like;
                    p.isReposted = !!p.viewer.repost;
                }
            });

            return mappedPosts;
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);
export const fetchPostReplies = createAsyncThunk(
    'posts/fetchReplies',
    async ({ postId, skip = 0, take = 20 }: { postId: string; skip?: number; take?: number }, { rejectWithValue }) => {
        try {
            const response = await fetch(
                `${API_BASE_URL}/posts/replies?uri=${encodeURIComponent(postId)}&skip=${skip}&take=${take}`,
                { credentials: 'include' }
            );
            if (!response.ok) return rejectWithValue('Failed to fetch replies');
            const data = await response.json();

            // Support both { posts, hasMore } shape and plain Post[] for backward compat
            const posts: Post[] = Array.isArray(data) ? data : (data.posts || []);
            const hasMore: boolean = Array.isArray(data) ? posts.length >= take : (data.hasMore ?? false);

            return { posts, postId, skip, hasMore };
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const fetchTrendingPosts = createAsyncThunk(
    'posts/fetchTrending',
    async (_, { rejectWithValue }) => {
        try {
            const response = await fetch(
                `${API_BASE_URL}/posts/trending`,
                { credentials: 'include' }
            );
            if (!response.ok) return rejectWithValue('Failed to fetch trending');
            const posts = await response.json() as Post[];
            return posts;
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const toggleBookmark = createAsyncThunk(
    'posts/toggleBookmark',
    async ({ post }: { post: Post }, { rejectWithValue }) => {
        try {
            const postId = post.id;
            const uri = post.uri;

            // Support both ID and URI for remote/local posts
            const identifier = uri || postId;
            const url = new URL(`${API_BASE_URL}/posts/${encodeURIComponent(identifier!)}/bookmark`);
            if (uri && uri.startsWith('at://')) url.searchParams.set('uri', uri);

            const response = await fetch(url.toString(), {
                method: 'POST',
                credentials: 'include'
            });

            if (!response.ok) return rejectWithValue('Failed to toggle bookmark');
            const data = await response.json();
            if (identifier) {
                updateCachedInteractionStatus(identifier, {
                    isBookmarked: data.isBookmarked,
                    bookmarksCount: data.bookmarksCount
                });
            }
            return { uri: uri || postId, isBookmarked: data.isBookmarked, bookmarksCount: data.bookmarksCount, post: post };
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const pinPost = createAsyncThunk(
    'posts/pin',
    async (postUri: string, { rejectWithValue }) => {
        try {
            const response = await fetch(`${API_BASE_URL}/posts/pin?uri=${encodeURIComponent(postUri)}`, {
                method: 'POST',
                credentials: 'include'
            });
            if (!response.ok) return rejectWithValue('Failed to pin post');
            return postUri;
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const unpinPost = createAsyncThunk(
    'posts/unpin',
    async (_, { rejectWithValue }) => {
        try {
            const response = await fetch(`${API_BASE_URL}/posts/unpin`, {
                method: 'POST',
                credentials: 'include'
            });
            if (!response.ok) return rejectWithValue('Failed to unpin post');
            return null;
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const fetchBookmarkedPosts = createAsyncThunk(
    'posts/fetchBookmarks',
    async ({ skip = 0, take = 20 }: { skip?: number; take?: number } = {}, { rejectWithValue }) => {
        try {
            const response = await fetch(`${API_BASE_URL}/posts/bookmarks?skip=${skip}&take=${take}`, {
                credentials: 'include'
            });
            if (!response.ok) return rejectWithValue('Failed to fetch bookmarks');
            const data = await response.json();

            return {
                posts: data.posts.map((p: any) => mapAtProtoPostToPost(p)),
                cursor: data.cursor || null
            };
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const fetchDiscoverPosts = createAsyncThunk(
    'posts/fetchDiscover',
    async ({ skip = 0, take = 20 }: { skip?: number; take?: number } = {}, { rejectWithValue }) => {
        try {
            const response = await fetch(
                `${API_BASE_URL}/posts/discover?skip=${skip}&take=${take}`,
                { credentials: 'include' }
            );
            if (!response.ok) return rejectWithValue('Failed to fetch discover feed');
            const data = await response.json();
            const rawPosts: any[] = Array.isArray(data) ? data : (data.posts || []);
            const posts = rawPosts.map((p: any) => mapAtProtoPostToPost(p));

            const hasMore: boolean = Array.isArray(data) ? posts.length >= take : (data.hasMore ?? false);

            return { posts, hasMore };
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);

export const fetchPostQuotes = createAsyncThunk<
    { posts: Post[], cursor: string | null, hasMore: boolean, sort: 'latest' | 'top' },
    { postUri: string, cursor?: string, limit?: number, sort?: 'latest' | 'top', cid?: string },
    { rejectValue: string }
>(
    'posts/fetchQuotes',
    async ({ postUri, cursor, limit = 20, sort = 'latest', cid }, { rejectWithValue }) => {
        try {
            const params = new URLSearchParams({ uri: postUri, limit: String(limit), sort });
            if (cursor) params.append('cursor', cursor);
            if (cid) params.append('cid', cid);

            const response = await fetch(`${API_BASE_URL}/posts/quotes?${params}`, {
                credentials: 'include'
            });
            const data = await response.json();
            if (!response.ok) return rejectWithValue(data.message || 'Failed to fetch quotes');

            const posts: Post[] = (data.posts || []);
            const resolvedSort: 'latest' | 'top' = data.sort === 'top' ? 'top' : sort;
            return { posts, cursor: data.cursor || null, hasMore: data.hasMore ?? !!data.cursor, sort: resolvedSort };
        } catch (error: any) {
            return rejectWithValue(error.message);
        }
    }
);


const postsSlice = createSlice({
    name: 'posts',
    initialState,
    reducers: {
        clearPosts: (state: PostsState) => {
            state.posts = [];
            state.bookmarkedPosts = [];
            state.bookmarkedFetched = false;
            state.hasMore = true;
            state.lastUserPostsFetch = 0;
            state.lastUserPostsUserId = null;
            state.lastUserPostsType = null;
            state.cursor = null;
        },
        updatePostStats: (state, action: PayloadAction<{ uri: string; tid?: string; likesCount: number; repostsCount: number; bookmarksCount: number; repliesCount: number; quotesCount: number; timestamp?: string }>) => {
            const { uri: actionUri, tid, timestamp, ...stats } = action.payload;

            // Try to find the canonical truth by all possible identifiers
            const truth = state.interactionTruth[actionUri] || (tid && state.interactionTruth[tid]);

            const updateInArray = (arr: Post[]) => {
                arr.forEach((p: Post) => {
                    recursivelyUpdatePost(p, actionUri, (post) => {
                        // COOLDOWN PROTECTION: Ignore SignalR updates if we've interacted with this post in the last 30 seconds,
                        // as the AppView stats are often stale immediately after a write.
                        const now = new Date();
                        const lastInteraction = truth?.lastInteractedAt ? new Date(truth.lastInteractedAt) : null;
                        const isCoolingDown = lastInteraction && (now.getTime() - lastInteraction.getTime() < 30000);

                        if (!isCoolingDown && (!timestamp || !post.lastUpdated || new Date(timestamp) >= new Date(post.lastUpdated))) {
                            // Favor our interactionTruth counts if they exist
                            if (stats.likesCount !== undefined) {
                                post.likesCount = (truth && truth.likesCount !== undefined) ? truth.likesCount : stats.likesCount;
                            }
                            if (stats.repostsCount !== undefined) {
                                post.repostsCount = (truth && truth.repostsCount !== undefined) ? truth.repostsCount : stats.repostsCount;
                            }
                            if (stats.bookmarksCount !== undefined) post.bookmarksCount = stats.bookmarksCount;
                            if (stats.repliesCount !== undefined) post.repliesCount = stats.repliesCount;
                            if (stats.quotesCount !== undefined) post.quotesCount = stats.quotesCount;
                            if (timestamp) post.lastUpdated = timestamp;
                        }
                    });
                });
            };
            updateInArray(state.posts);
            updateInArray(state.discoverPosts);
            updateInArray(state.trendingPosts);
            updateInArray(state.bookmarkedPosts);
            updateInArray(state.threadPosts);
        },
        updateUserPostStatus: (state, action: PayloadAction<{ uri: string; isLiked?: boolean; isReposted?: boolean; isBookmarked?: boolean; timestamp?: string }>) => {
            const { uri: actionUri, timestamp, ...status } = action.payload;
            const truth = state.interactionTruth[actionUri];

            const updateInArray = (arr: Post[]) => {
                arr.forEach((p: Post) => {
                    recursivelyUpdatePost(p, actionUri, (post) => {
                        if (!timestamp || !post.lastUpdated || new Date(timestamp) >= new Date(post.lastUpdated)) {
                            // Protect optimistic states from SignalR overwrites
                            const finalStatus = { ...status };
                            if (truth) {
                                if (status.isLiked !== undefined && truth.isLiked !== undefined) finalStatus.isLiked = truth.isLiked;
                                if (status.isReposted !== undefined && truth.isReposted !== undefined) finalStatus.isReposted = truth.isReposted;
                                if (status.isBookmarked !== undefined && truth.isBookmarked !== undefined) finalStatus.isBookmarked = truth.isBookmarked;
                            }
                            Object.assign(post, finalStatus);
                            if (timestamp) post.lastUpdated = timestamp;
                        }
                    });
                });
            };
            updateInArray(state.posts);
            updateInArray(state.discoverPosts);
            updateInArray(state.trendingPosts);
            updateInArray(state.bookmarkedPosts);
            updateInArray(state.threadPosts);
        },
        removePost: (state, action: PayloadAction<string>) => {
            const postUri = action.payload;
            state.posts = state.posts.filter((p: Post) => p.uri !== postUri);
            state.discoverPosts = state.discoverPosts.filter((p: Post) => p.uri !== postUri);
            state.trendingPosts = state.trendingPosts.filter((p: Post) => p.uri !== postUri);
            state.bookmarkedPosts = state.bookmarkedPosts.filter((p: Post) => p.uri !== postUri);
        },
        receiveNewPost: (state, action: PayloadAction<Post>) => {
            const newPost = action.payload;
            // Avoid duplicates
            const exists = state.posts.some(p => p.uri === newPost.uri);
            if (!exists) {
                // Prepend to the main feed
                state.posts = [newPost, ...state.posts];
            }
        },
        clearThreadPosts: (state) => {
            state.threadPosts = [];
        },
        /**
         * Seed interactionTruth from posts fetched outside of Redux thunks
         * (e.g. ProfileTabContent which stores posts in local component state).
         * Calling this after a local fetch ensures PostCard reads the correct
         * isLiked / isReposted / isBookmarked values from the global truth store,
         * and that any stale truth from a previous timeline load is overwritten
         * with the fresher, re-enriched data from the backend.
         */
        seedInteractionTruth: (state, action: PayloadAction<Post[]>) => {
            syncPostsWithTruth(state, action.payload);
        },
        applyLocalInteractionStatuses: (state, action: PayloadAction<InteractionStatus[]>) => {
            action.payload.forEach(status => {
                const uriKey = status.uri?.toLowerCase();
                const isMutating = Object.keys(state.actionLoading).some(
                    k => state.actionLoading[k] && k.toLowerCase() === uriKey
                );
                if (isMutating) return;

                const postUpdate: Partial<Post> = {
                    uri: status.uri,
                    tid: status.tid ?? undefined,
                    isLiked: status.isLiked,
                    isReposted: status.isReposted,
                    isBookmarked: status.isBookmarked,
                    bookmarksCount: status.bookmarksCount,
                    viewer: {
                        like: status.likeUri ?? undefined,
                        repost: status.repostUri ?? undefined
                    }
                };
                updateInteractionTruth(state, postUpdate as Post, true);
            });
        },
        applyRemoteViewerStates: (state, action: PayloadAction<InteractionStatus[]>) => {
            action.payload.forEach(status => {
                // Remote AppView never tracks our local Bookmarks, so never pass isBookmarked or bookmarksCount here
                const postUpdate: Partial<Post> = {
                    uri: status.uri,
                    tid: status.tid ?? undefined,
                    isLiked: status.isLiked || undefined,
                    isReposted: status.isReposted || undefined,
                    viewer: {
                        like: status.likeUri ?? undefined,
                        repost: status.repostUri ?? undefined
                    }
                };
                updateInteractionTruth(state, postUpdate as Post, false);
            });
        },
        clearSearchResults: (state: PostsState) => {
            state.searchPostsByTab = {};
            state.searchHasMoreByTab = {};
            state.searchFetchedByTab = {};
            state.posts = [];
        },
        /**
         * Update author info in all posts by a specific user
         * Used when profile is updated to immediately reflect changes in posts
         */
        updateAuthorInPosts: (state, action: PayloadAction<{ userIdentifier: string; updates: Partial<any> }>) => {
            const { userIdentifier, updates } = action.payload;

            console.log('[postsSlice] updateAuthorInPosts called with:', { userIdentifier, updates });
            console.log('[postsSlice] Total posts to check:', state.posts.length);

            // Log first post author to see what we're dealing with
            if (state.posts.length > 0 && state.posts[0].author) {
                console.log('[postsSlice] First post author:', {
                    id: state.posts[0].author.id,
                    did: state.posts[0].author.did,
                    handle: state.posts[0].author.handle,
                    username: state.posts[0].author.username
                });
            }

            let updateCount = 0;

            const updatePostAuthor = (post: Post) => {
                // Check if the post author matches the identifier
                if (post.author) {
                    const authorIdentifiers = identifiersForUser(post.author);
                    const normalizedUserIdentifier = normalizeIdentifier(userIdentifier);
                    const matches = authorIdentifiers.includes(normalizedUserIdentifier);

                    if (matches) {
                        console.log('[postsSlice] Updating author in post:', post.id || post.uri, 'old avatar:', post.author.avatarUrl, 'new avatar:', updates.avatarUrl);
                        post.author = { ...post.author, ...updates };
                        updateCount++;
                    }
                }

                // Also update repostedBy if it matches
                if (post.repostedBy && userMatchesIdentifier(post.repostedBy, userIdentifier)) {
                    post.repostedBy = { ...post.repostedBy, ...updates };
                    updateCount++;
                }

                // Recursively update nested posts
                if (post.quotePost) {
                    updatePostAuthor(post.quotePost);
                }
                if (post.parentPost) {
                    updatePostAuthor(post.parentPost);
                }
            };

            // Update all post arrays
            state.posts.forEach(updatePostAuthor);
            state.threadPosts.forEach(updatePostAuthor);
            state.discoverPosts.forEach(updatePostAuthor);
            state.trendingPosts.forEach(updatePostAuthor);
            state.bookmarkedPosts.forEach(updatePostAuthor);

            // Update search results
            Object.values(state.searchPostsByTab || {}).forEach((posts: any) => {
                posts.forEach(updatePostAuthor);
            });

            console.log('[postsSlice] Updated', updateCount, 'author references in posts');
        },
        // Optimistic deletion triggered by RTK Query mutation
        deleteOptimistic: (state, action: PayloadAction<string>) => {
            const deletedUri = action.payload;
            const deletedId = deletedUri.includes('/') ? deletedUri.split('/').pop()! : deletedUri;
            const isDeletedPost = (p: Post) =>
                p.uri === deletedUri ||
                (deletedId && (p.tid === deletedId || p.id === deletedId)) ||
                (p.uri && p.uri.endsWith('/' + deletedId));
            // Optimistically remove from all arrays
            state.posts = state.posts.filter((p: Post) => !isDeletedPost(p));
            state.discoverPosts = state.discoverPosts.filter((p: Post) => !isDeletedPost(p));
            state.trendingPosts = state.trendingPosts.filter((p: Post) => !isDeletedPost(p));
            state.bookmarkedPosts = state.bookmarkedPosts.filter((p: Post) => !isDeletedPost(p));
            state.threadPosts = state.threadPosts.filter((p: Post) => !isDeletedPost(p));
        },
    },

    extraReducers: (builder) => {
        builder
            .addCase(hydrateInteractionsAsync.fulfilled, () => {
                // Local DB and remote AppView updates are already dispatched immediately via
                // applyLocalInteractionStatuses and applyRemoteViewerStates inside the thunk.
            })
            // Fetch Timeline
            .addCase(fetchTimeline.pending, (state: PostsState) => {
                state.isLoading = true;
                state.timelineLoading = true;
                // Only clear if we have no posts yet, otherwise keep them until fetch completes
                if (state.posts.length === 0) {
                    state.posts = [];
                }
            })
            .addCase(fetchTimeline.fulfilled, (state: PostsState, action: any) => {
                state.isLoading = false;
                state.timelineLoading = false;
                const { skip } = action.meta.arg;

                if (skip === 0) {
                    state.posts = action.payload.posts;
                    state.lastTimelineFetch = Date.now();
                    // Invalidate profile cache since we overwrote the shared posts array
                    state.lastUserPostsUserId = null;
                    state.lastUserPostsType = null;
                } else {
                    const existingUris = new Set(state.posts.map((p: Post) => p.uri));
                    const newPosts = action.payload.posts.filter((p: Post) => !existingUris.has(p.uri));
                    state.posts = [...state.posts, ...newPosts];
                }
                syncPostsWithTruth(state, action.payload.posts);
                state.hasMore = action.payload.posts.length > 0;
            })
            .addCase(fetchTimeline.rejected, (state: PostsState, action) => {
                state.isLoading = false;
                state.timelineLoading = false;
                state.error = action.payload as string;
            })
            // Fetch Trending Posts
            .addCase(fetchTrendingPosts.pending, (state: PostsState) => {
                state.isLoading = true;
            })
            .addCase(fetchTrendingPosts.fulfilled, (state: PostsState, action: PayloadAction<Post[]>) => {
                state.isLoading = false;
                state.trendingPosts = action.payload;
                syncPostsWithTruth(state, action.payload);
            })
            .addCase(fetchTrendingPosts.rejected, (state: PostsState, action) => {
                state.isLoading = false;
                state.error = action.payload as string;
            })
            // Fetch User Posts
            .addCase(fetchUserPosts.pending, (state: PostsState, action: any) => {
                state.isLoading = true;
                const { skip, userId } = action.meta.arg;
                // Clear only if it's the first page AND we're switching users or have no posts
                if (skip === 0 || !skip) {
                    const currentAuthorId = state.posts[0]?.author?.id;
                    if (currentAuthorId !== userId) {
                        state.posts = [];
                    }
                }
            })
            .addCase(fetchUserPosts.fulfilled, (state: PostsState, action: any) => {
                state.isLoading = false;
                const { posts, userId, cursor, type } = action.payload;
                const { skip = 0, take = 20 } = action.meta.arg || {};

                const dedupedFetchedPosts = dedupePostsByIdentity(posts);
                let appendedCount = 0;

                if (skip === 0) {
                    state.posts = dedupedFetchedPosts;
                    appendedCount = dedupedFetchedPosts.length;
                    state.lastUserPostsFetch = Date.now();
                    state.lastUserPostsUserId = userId;
                    state.lastUserPostsType = type || 'posts';
                } else {
                    const existingKeys = new Set(
                        state.posts
                            .map((p: Post) => getPostIdentityKey(p))
                            .filter(Boolean)
                    );
                    if (state.lastUserPostsUserId !== userId && state.lastUserPostsUserId !== null) {
                        // If the currently viewed profile user has changed, don't append stale pagination!
                        // If it's null, we might be on timeline, we definitely shouldn't append.
                    } else if (state.lastUserPostsUserId === userId) {
                        const newPosts = dedupedFetchedPosts.filter((p: Post) => {
                            const key = getPostIdentityKey(p);
                            if (!key) return true;
                            if (existingKeys.has(key)) return false;
                            existingKeys.add(key);
                            return true;
                        });
                        state.posts = [...state.posts, ...newPosts];
                        appendedCount = newPosts.length;
                    }
                }

                syncPostsWithTruth(state, posts);
                state.hasMore = posts.length >= take && appendedCount > 0;
                state.cursor = state.hasMore ? (cursor ?? String(skip + posts.length)) : null;
            })
            .addCase(fetchUserPosts.rejected, (state: PostsState, action) => {
                state.isLoading = false;
                state.error = action.payload as string;
                state.lastUserPostsFetch = Date.now();
                const { userId, type } = (action.meta as any).arg || {};
                state.lastUserPostsUserId = userId;
                state.lastUserPostsType = type || 'posts';
            })
            // Create Post
            .addCase(createPost.pending, (state: PostsState) => {
                state.isLoading = true;
                state.error = null;
            })
            .addCase(createPost.fulfilled, (state: PostsState, action: any) => {
                state.isLoading = false;
                const newPost = action.payload;

                // Override parent IDs with the URIs passed to the thunk
                // This is critical because the backend returns local GUIDs, 
                // but remote posts in our UI are identified by their AT URIs/TIDs.
                if (action.meta.arg.replyToPostId) {
                    newPost.replyToPostId = action.meta.arg.replyToPostId;
                }
                if (action.meta.arg.quotePostId) {
                    newPost.quotePostId = action.meta.arg.quotePostId;
                }

                // If backend didn't populate quotePost DTO (e.g. cache miss), look it up in local state
                if (action.meta.arg.quotePostId && !newPost.quotePost) {
                    const qid = action.meta.arg.quotePostId;
                    const findPost = (arr: Post[]) =>
                        arr.find(p =>
                            p.id === qid ||
                            p.tid === qid ||
                            (p.uri && (p.uri === qid || p.uri.endsWith('/' + qid)))
                        );
                    newPost.quotePost =
                        findPost(state.posts) ||
                        findPost(state.trendingPosts) ||
                        findPost(state.discoverPosts) ||
                        null;
                }

                // Prepend the new post to the store (avoids duplicate)
                if (!state.posts.some(p => p.uri === newPost.uri)) {
                    state.posts.unshift(newPost);
                }

                // Invalidate profile post cache so it refreshes on next navigation
                state.lastUserPostsFetch = 0;

                // Optimistically update the parent post's repliesCount
                if (newPost.replyToPostId) {
                    const updateInArray = (arr: Post[]) => {
                        const parent = arr.find(p =>
                            p.id === newPost.replyToPostId ||
                            p.tid === newPost.replyToPostId ||
                            (p.uri && (p.uri === newPost.replyToPostId || p.uri.endsWith('/' + newPost.replyToPostId)))
                        );
                        if (parent) {
                            parent.repliesCount = (parent.repliesCount || 0) + 1;
                        }
                    };
                    updateInArray(state.posts);
                    updateInArray(state.discoverPosts);
                    updateInArray(state.trendingPosts);
                }

                // Optimistically update parent's quotesCount if this is a quote
                if (newPost.quotePostId) {
                    const updateInArray = (arr: Post[]) => {
                        const quoted = arr.find(p =>
                            p.id === newPost.quotePostId ||
                            p.tid === newPost.quotePostId ||
                            (p.uri && (p.uri === newPost.quotePostId || p.uri.endsWith('/' + newPost.quotePostId)))
                        );
                        if (quoted) {
                            quoted.quotesCount = (quoted.quotesCount || 0) + 1;
                        }
                    };
                    updateInArray(state.posts);
                    updateInArray(state.discoverPosts);
                    updateInArray(state.trendingPosts);
                }

                // Problem 4 Fix: Prepend the new reply to threadPosts if the parent is present
                if (newPost.replyToPostId) {
                    const parent = state.threadPosts.find(p =>
                        p.id === newPost.replyToPostId ||
                        p.tid === newPost.replyToPostId ||
                        (p.uri && (p.uri === newPost.replyToPostId || p.uri.endsWith('/' + newPost.replyToPostId)))
                    );
                    if (parent) {
                        // Deduplicate by URI before unshifting
                        if (!state.threadPosts.some(p => p.uri === newPost.uri)) {
                            state.threadPosts.unshift(newPost);
                        }
                    }
                }
            })
            .addCase(createPost.rejected, (state: PostsState, action) => {
                state.isLoading = false;
                state.error = action.payload as string;
            })
            .addCase(toggleLike.pending, (state: PostsState, action) => {
                const { uri: actionUri, currentLikesCount } = action.meta.arg;
                state.actionLoading[actionUri] = true;

                // Optimistic Update
                const actionUriLower = actionUri.toLowerCase();
                const existingTruth = state.interactionTruth[actionUriLower];
                const baseLikesCount = existingTruth?.likesCount ?? currentLikesCount ?? 0;

                // Create a post update object to use with updateInteractionTruth
                const postUpdate: Partial<Post> = {
                    uri: actionUri,
                    isLiked: !existingTruth?.isLiked,
                    likesCount: existingTruth?.isLiked
                        ? Math.max(0, baseLikesCount - 1)
                        : baseLikesCount + 1,
                    lastInteractedAt: new Date().toISOString()
                };

                // Find the post in any array to get all its identifiers
                const findPostInArrays = () => {
                    for (const arr of [state.posts, state.discoverPosts, state.trendingPosts, state.bookmarkedPosts, state.threadPosts]) {
                        const found = arr.find(p => p.uri === actionUri || p.id === actionUri || p.tid === actionUri);
                        if (found) return found;
                    }
                    return null;
                };

                const foundPost = findPostInArrays();
                if (foundPost) {
                    postUpdate.id = foundPost.id;
                    postUpdate.tid = foundPost.tid;
                    postUpdate.author = foundPost.author;
                }

                // Use updateInteractionTruth to ensure all keys are updated
                updateInteractionTruth(state, postUpdate as Post);

                const updateInArray = (arr: Post[]) => {
                    arr.forEach(p => {
                        recursivelyUpdatePost(p, actionUri, (post) => {
                            const wasLiked = post.isLiked;
                            post.isLiked = !wasLiked;
                            post.likesCount = wasLiked ? Math.max(0, post.likesCount - 1) : post.likesCount + 1;
                        }, state);
                    });
                };
                updateInArray(state.posts);
                updateInArray(state.discoverPosts);
                updateInArray(state.trendingPosts);
                updateInArray(state.bookmarkedPosts);
                updateInArray(state.threadPosts);
            })
            .addCase(toggleLike.fulfilled, (state: PostsState, action: PayloadAction<{ uri: string, isLiked: boolean, likeUri?: string, likesCount?: number }>) => {
                const actionUri = action.payload.uri;
                state.actionLoading[actionUri] = false;

                const serverIsLiked = action.payload.isLiked;
                const existingKeys = [actionUri.toLowerCase()];

                // Find any existing truth under this URI
                const existing = state.interactionTruth[actionUri.toLowerCase()];

                // Create a post update object to use with updateInteractionTruth
                const postUpdate: Partial<Post> = {
                    uri: actionUri,
                    isLiked: serverIsLiked,
                    likesCount: existing?.likesCount,
                    viewer: { ...existing?.viewer, like: action.payload.likeUri }
                };

                // Use updateInteractionTruth to ensure all keys are updated
                updateInteractionTruth(state, postUpdate as Post);

                const updateInArray = (arr: Post[]) => {
                    arr.forEach(p => {
                        recursivelyUpdatePost(p, actionUri, (post) => {
                            post.isLiked = action.payload.isLiked;
                            // Intentionally omit updating post.likesCount here to preserve optimistic count
                            if (!post.viewer) post.viewer = {};
                            post.viewer.like = action.payload.likeUri;
                            post.lastUpdated = new Date().toISOString();
                        }, state);
                    });
                };
                updateInArray(state.posts);
                updateInArray(state.discoverPosts);
                updateInArray(state.trendingPosts);
                updateInArray(state.bookmarkedPosts);
                updateInArray(state.threadPosts);
            })
            .addCase(toggleLike.rejected, (state: PostsState, action) => {
                const { uri: actionUri } = action.meta.arg;
                state.actionLoading[actionUri] = false;

                // Rollback global truth
                state.interactionTruth[actionUri] = {
                    ...state.interactionTruth[actionUri],
                    isLiked: !state.interactionTruth[actionUri]?.isLiked,
                    likesCount: state.interactionTruth[actionUri]?.isLiked
                        ? Math.max(0, (state.interactionTruth[actionUri]?.likesCount || 0) - 1)
                        : (state.interactionTruth[actionUri]?.likesCount || 0) + 1
                };

                // Rollback on Error in arrays
                const updateInArray = (arr: Post[]) => {
                    arr.forEach(p => {
                        recursivelyUpdatePost(p, actionUri, (post) => {
                            const wasLiked = post.isLiked;
                            post.isLiked = !wasLiked;
                            post.likesCount = wasLiked ? Math.max(0, post.likesCount - 1) : post.likesCount + 1;
                        }, state);
                    });
                };
                updateInArray(state.posts);
                updateInArray(state.discoverPosts);
                updateInArray(state.trendingPosts);
                updateInArray(state.bookmarkedPosts);
                updateInArray(state.threadPosts);
                state.error = action.payload as string;
            })
            .addCase(repostPost.pending, (state: PostsState, action) => {
                const { uri: actionUri, currentRepostsCount } = action.meta.arg;
                state.actionLoading[actionUri] = true;

                const actionUriLower = actionUri.toLowerCase();
                const existingTruth = state.interactionTruth[actionUriLower];
                const baseRepostsCount = existingTruth?.repostsCount ?? currentRepostsCount ?? 0;

                // Create a post update object to use with updateInteractionTruth
                const postUpdate: Partial<Post> = {
                    uri: actionUri,
                    isReposted: !existingTruth?.isReposted,
                    repostsCount: existingTruth?.isReposted
                        ? Math.max(0, baseRepostsCount - 1)
                        : baseRepostsCount + 1,
                    lastInteractedAt: new Date().toISOString()
                };

                // Find the post in any array to get all its identifiers
                const findPostInArrays = () => {
                    for (const arr of [state.posts, state.discoverPosts, state.trendingPosts, state.bookmarkedPosts, state.threadPosts]) {
                        const found = arr.find(p => p.uri === actionUri || p.id === actionUri || p.tid === actionUri);
                        if (found) return found;
                    }
                    return null;
                };

                const foundPost = findPostInArrays();
                if (foundPost) {
                    postUpdate.id = foundPost.id;
                    postUpdate.tid = foundPost.tid;
                    postUpdate.author = foundPost.author;
                }

                // Use updateInteractionTruth to ensure all keys are updated
                updateInteractionTruth(state, postUpdate as Post);

                const updateInArray = (arr: Post[]) => {
                    arr.forEach(p => {
                        recursivelyUpdatePost(p, actionUri, (post) => {
                            const wasReposted = post.isReposted;
                            post.isReposted = !wasReposted;
                            post.repostsCount = wasReposted ? Math.max(0, post.repostsCount - 1) : post.repostsCount + 1;
                        }, state);
                    });
                };
                updateInArray(state.posts);
                updateInArray(state.discoverPosts);
                updateInArray(state.trendingPosts);
                updateInArray(state.bookmarkedPosts);
                updateInArray(state.threadPosts);
            })
            .addCase(repostPost.fulfilled, (state: PostsState, action: PayloadAction<{ uri: string, isReposted: boolean, repostUri?: string, repostsCount?: number }>) => {
                const actionUri = action.payload.uri;
                state.actionLoading[actionUri] = false;

                const serverIsReposted = action.payload.isReposted;
                const actionUriLower = actionUri.toLowerCase();
                const existing = state.interactionTruth[actionUriLower];

                // Create a post update object to use with updateInteractionTruth
                const postUpdate: Partial<Post> = {
                    uri: actionUri,
                    isReposted: serverIsReposted,
                    repostsCount: existing?.repostsCount,
                    viewer: { ...existing?.viewer, repost: action.payload.repostUri }
                };

                // Use updateInteractionTruth to ensure all keys are updated
                updateInteractionTruth(state, postUpdate as Post);

                const updateInArray = (arr: Post[]) => {
                    arr.forEach(p => {
                        recursivelyUpdatePost(p, actionUri, (post) => {
                            post.isReposted = action.payload.isReposted;
                            // Intentionally omit updating post.repostsCount here to preserve optimistic count

                            if (!post.viewer) post.viewer = {};
                            post.viewer.repost = action.payload.repostUri;
                            post.lastUpdated = new Date().toISOString();
                        }, state);
                    });
                };
                updateInArray(state.posts);
                updateInArray(state.discoverPosts);
                updateInArray(state.trendingPosts);
                updateInArray(state.bookmarkedPosts);
                updateInArray(state.threadPosts);
                // Invalidate profile post cache so reposts appear/disappear on next profile visit
                state.lastUserPostsFetch = 0;
            })
            .addCase(repostPost.rejected, (state: PostsState, action) => {
                const { uri: actionUri } = action.meta.arg;
                state.actionLoading[actionUri] = false;

                // Rollback global truth
                state.interactionTruth[actionUri] = {
                    ...state.interactionTruth[actionUri],
                    isReposted: !state.interactionTruth[actionUri]?.isReposted,
                    repostsCount: state.interactionTruth[actionUri]?.isReposted
                        ? Math.max(0, (state.interactionTruth[actionUri]?.repostsCount || 0) - 1)
                        : (state.interactionTruth[actionUri]?.repostsCount || 0) + 1
                };

                // Rollback in arrays
                const updateInArray = (arr: Post[]) => {
                    arr.forEach(p => {
                        recursivelyUpdatePost(p, actionUri, (post) => {
                            const wasReposted = post.isReposted;
                            post.isReposted = !wasReposted;
                            post.repostsCount = wasReposted ? Math.max(0, post.repostsCount - 1) : post.repostsCount + 1;
                        });
                    });
                };
                updateInArray(state.posts);
                updateInArray(state.discoverPosts);
                updateInArray(state.trendingPosts);
                updateInArray(state.bookmarkedPosts);
                updateInArray(state.threadPosts);
            })
            // Update Post
            .addCase(updatePost.pending, (state) => {
                state.isLoading = true;
            })
            .addCase(updatePost.fulfilled, (state, action) => {
                state.isLoading = false;
                const updatedPost = action.payload;
                const updatedUri = updatedPost.uri?.toLowerCase();
                const updatedTid = updatedPost.tid?.toLowerCase() || (updatedUri ? updatedUri.split('/').pop() : undefined);
                const matchesUpdated = (p: Post) => {
                    const pUri = p.uri?.toLowerCase();
                    const pTid = p.tid?.toLowerCase() || (pUri ? pUri.split('/').pop() : undefined);
                    return (
                        p.id === updatedPost.id ||
                        (!!updatedUri && pUri === updatedUri) ||
                        (!!updatedTid && pTid === updatedTid) ||
                        (!!updatedTid && !!pUri && pUri.endsWith('/' + updatedTid))
                    );
                };
                const mergeEdited = (existing: Post): Post => ({
                    ...existing,
                    content: updatedPost.content,
                    facets: updatedPost.facets ?? existing.facets,
                    editedAt: updatedPost.editedAt ?? existing.editedAt,
                    cid: updatedPost.cid ?? existing.cid,
                    media: updatedPost.media ?? existing.media,
                    images: updatedPost.images ?? existing.images,
                    linkPreview: updatedPost.linkPreview ?? existing.linkPreview,
                    labels: updatedPost.labels ?? existing.labels,
                    id: existing.id,
                    uri: existing.uri || updatedPost.uri,
                    tid: existing.tid || updatedPost.tid,
                });
                const updateInArray = (arr: Post[]) => {
                    for (let i = 0; i < arr.length; i++) {
                        if (matchesUpdated(arr[i])) {
                            arr[i] = mergeEdited(arr[i]);
                        }
                        if (arr[i].quotePost && matchesUpdated(arr[i].quotePost!)) {
                            arr[i].quotePost = mergeEdited(arr[i].quotePost!);
                        }
                        if (arr[i].parentPost && matchesUpdated(arr[i].parentPost!)) {
                            arr[i].parentPost = mergeEdited(arr[i].parentPost!);
                        }
                    }
                };
                updateInArray(state.posts);
                updateInArray(state.discoverPosts);
                updateInArray(state.trendingPosts);
                updateInArray(state.bookmarkedPosts);
                updateInArray(state.threadPosts);
                Object.values(state.searchPostsByTab || {}).forEach((tabPosts) => {
                    if (Array.isArray(tabPosts)) updateInArray(tabPosts);
                });

                // Immediately push edited fields into interactionTruth so every PostCard
                // (including virtualized Feed/Profile/List/Quote cards) updates with zero delay.
                // Media/images are intentionally omitted here because media is locked during edits
                // and the SQL DTO may omit AppView-enriched image/video fields.
                const truthKeys = new Set<string>();
                if (updatedPost.id) truthKeys.add(updatedPost.id.toLowerCase());
                if (updatedUri) truthKeys.add(updatedUri);
                if (updatedTid) truthKeys.add(updatedTid);
                if (action.meta.arg.id) truthKeys.add(action.meta.arg.id.toLowerCase());

                let truthEntry: Partial<Post> | undefined;
                for (const key of Array.from(truthKeys)) {
                    if (state.interactionTruth[key]) {
                        truthEntry = state.interactionTruth[key];
                        break;
                    }
                }
                const nextTruth: Partial<Post> = {
                    ...(truthEntry || {}),
                    content: updatedPost.content,
                };
                if (updatedPost.facets !== undefined && updatedPost.facets !== null) nextTruth.facets = updatedPost.facets;
                if (updatedPost.editedAt !== undefined && updatedPost.editedAt !== null) nextTruth.editedAt = updatedPost.editedAt;
                if (updatedPost.cid !== undefined && updatedPost.cid !== null) nextTruth.cid = updatedPost.cid;
                if (updatedPost.labels !== undefined && updatedPost.labels !== null) nextTruth.labels = updatedPost.labels;
                truthKeys.forEach((key) => {
                    state.interactionTruth[key] = nextTruth;
                });
                state.lastUpdated = new Date().toISOString();
            })
            .addCase(updatePost.rejected, (state, action) => {
                state.isLoading = false;
                state.error = action.payload as string;
            })
            // Delete Post - Optimistic deletion
            .addCase(deletePost.pending, (state: PostsState, action) => {
                const deletedUri = action.meta.arg; // the postUri being deleted
                const deletedId = deletedUri.includes('/') ? deletedUri.split('/').pop()! : deletedUri;
                const isDeletedPost = (p: Post) =>
                    p.uri === deletedUri ||
                    (deletedId && (p.tid === deletedId || p.id === deletedId)) ||
                    (p.uri && p.uri.endsWith('/' + deletedId));
                // Optimistically remove from all arrays
                state.posts = state.posts.filter((p: Post) => !isDeletedPost(p));
                state.discoverPosts = state.discoverPosts.filter((p: Post) => !isDeletedPost(p));
                state.trendingPosts = state.trendingPosts.filter((p: Post) => !isDeletedPost(p));
                state.bookmarkedPosts = state.bookmarkedPosts.filter((p: Post) => !isDeletedPost(p));
                state.threadPosts = state.threadPosts.filter((p: Post) => !isDeletedPost(p));
            })
            .addCase(deletePost.fulfilled, (state: PostsState, action: PayloadAction<string>) => {
                const deletedUri = action.payload; // original postUri passed in
                // Extract TID/ID from the URI for broader matching
                const deletedId = deletedUri.includes('/') ? deletedUri.split('/').pop()! : deletedUri;
                const isDeletedPost = (p: Post) =>
                    p.uri === deletedUri ||
                    (deletedId && (p.tid === deletedId || p.id === deletedId)) ||
                    (p.uri && p.uri.endsWith('/' + deletedId));
                state.posts = state.posts.filter((p: Post) => !isDeletedPost(p));
                state.discoverPosts = state.discoverPosts.filter((p: Post) => !isDeletedPost(p));
                state.trendingPosts = state.trendingPosts.filter((p: Post) => !isDeletedPost(p));
                state.bookmarkedPosts = state.bookmarkedPosts.filter((p: Post) => !isDeletedPost(p));
                state.threadPosts = state.threadPosts.filter((p: Post) => !isDeletedPost(p));
                // Invalidate profile post cache so it re-fetches on next navigation
                state.lastUserPostsFetch = 0;
            })
            // Fetch Post By ID
            .addCase(fetchPostById.pending, (state: PostsState) => {
                state.isThreadLoading = true;
                state.threadError = null;
            })
            .addCase(fetchPostById.fulfilled, (state: PostsState, action: any) => {
                state.isThreadLoading = false;
                const fetchedPosts: Post[] = Array.isArray(action.payload) ? action.payload : [action.payload];
                fetchedPosts.forEach(fetchedPost => {
                    // Deduplicate by URI or ID (if ID is not empty)
                    const index = state.threadPosts.findIndex(p =>
                        (fetchedPost.uri && p.uri === fetchedPost.uri) ||
                        (fetchedPost.id && p.id === fetchedPost.id && fetchedPost.id !== '')
                    );

                    if (index !== -1) {
                        const existingPost = state.threadPosts[index];
                        state.threadPosts[index] = mergePostSnapshot(existingPost, fetchedPost);
                    } else {
                        // Problem 3 Fix: Apply existing interactionTruth to new posts before pushing
                        const uriStr = fetchedPost.uri?.toLowerCase() || '';
                        const idStr = fetchedPost.id?.toLowerCase() || '';
                        const tidStr = fetchedPost.tid?.toLowerCase() || '';
                        const truth = state.interactionTruth[uriStr] || state.interactionTruth[idStr] || state.interactionTruth[tidStr];
                        if (truth) {
                            if (truth.isLiked === true) fetchedPost.isLiked = true;
                            if (truth.isReposted === true) fetchedPost.isReposted = true;
                            if (truth.isBookmarked === true) fetchedPost.isBookmarked = true;
                            if (truth.likesCount !== undefined) fetchedPost.likesCount = truth.likesCount;
                            if (truth.repostsCount !== undefined) fetchedPost.repostsCount = truth.repostsCount;
                            if (truth.viewer) fetchedPost.viewer = truth.viewer;
                        }
                        state.threadPosts.push(fetchedPost);
                    }
                });
                syncPostsWithTruth(state, fetchedPosts);
            })
            .addCase(fetchPostById.rejected, (state: PostsState, action) => {
                state.isThreadLoading = false;
                state.threadError = action.payload as string;
            })
            // toggleBookmark
            .addCase(toggleBookmark.pending, (state: PostsState, action) => {
                const { post: actionPost } = action.meta.arg;
                const actionUri = actionPost.uri || actionPost.id || actionPost.tid || '';
                const truthKey = actionUri.toLowerCase();
                state.actionLoading[actionUri] = true;

                // Optimistic Update
                const existingTruth = state.interactionTruth[truthKey];
                const wasBookmarked = existingTruth?.isBookmarked ?? actionPost.isBookmarked ?? false;
                const nextBookmarked = !wasBookmarked;
                const baseCount = existingTruth?.bookmarksCount ?? actionPost.bookmarksCount ?? 0;
                const nextCount = wasBookmarked ? Math.max(0, baseCount - 1) : baseCount + 1;

                updateInteractionTruth(state, {
                    ...actionPost,
                    isBookmarked: nextBookmarked,
                    bookmarksCount: nextCount
                }, true);

                const updateInArray = (arr: Post[]) => {
                    arr.forEach(p => {
                        recursivelyUpdatePost(p, actionUri, (post) => {
                            const pWas = post.isBookmarked;
                            post.isBookmarked = !pWas;
                            post.bookmarksCount = pWas ? Math.max(0, post.bookmarksCount - 1) : post.bookmarksCount + 1;
                        }, state);
                    });
                };
                updateInArray(state.posts);
                updateInArray(state.discoverPosts);
                updateInArray(state.trendingPosts);
                updateInArray(state.bookmarkedPosts);
                updateInArray(state.threadPosts);

                if (state.bookmarkedFetched) {
                    if (nextBookmarked) {
                        if (!state.bookmarkedPosts.some(p => matchesPost(p, actionPost))) {
                            state.bookmarkedPosts = [
                                { ...actionPost, isBookmarked: true, bookmarksCount: nextCount },
                                ...state.bookmarkedPosts
                            ];
                        }
                    } else {
                        state.bookmarkedPosts = state.bookmarkedPosts.filter(p => !matchesPost(p, actionPost));
                    }
                }
            })
            .addCase(toggleBookmark.fulfilled, (state: PostsState, action: PayloadAction<{ uri: string, isBookmarked: boolean, post: Post, bookmarksCount?: number }>) => {
                const actionUri = action.payload.uri;
                const truthKey = actionUri.toLowerCase();
                state.actionLoading[actionUri] = false;

                const serverIsBookmarked = action.payload.isBookmarked;
                const existing = state.interactionTruth[truthKey];
                const shouldTrustServerCount = serverIsBookmarked === existing?.isBookmarked;
                const resolvedCount = (shouldTrustServerCount && action.payload.bookmarksCount !== undefined)
                    ? action.payload.bookmarksCount
                    : (existing?.bookmarksCount ?? action.payload.post.bookmarksCount ?? 0);

                updateInteractionTruth(state, {
                    ...action.payload.post,
                    uri: actionUri,
                    isBookmarked: serverIsBookmarked,
                    bookmarksCount: resolvedCount
                }, true);

                const updateInArray = (arr: Post[]) => {
                    arr.forEach(p => {
                        recursivelyUpdatePost(p, actionUri, (post) => {
                            post.isBookmarked = action.payload.isBookmarked;
                            if (action.payload.bookmarksCount !== undefined) post.bookmarksCount = action.payload.bookmarksCount;
                            post.lastUpdated = new Date().toISOString();
                        }, state);
                    });
                };
                updateInArray(state.posts);
                updateInArray(state.discoverPosts);
                updateInArray(state.trendingPosts);
                updateInArray(state.bookmarkedPosts);
                updateInArray(state.threadPosts);

                // Keep bookmarkedPosts in sync for immediate /saved navigation
                if (!action.payload.isBookmarked) {
                    state.bookmarkedPosts = state.bookmarkedPosts.filter(p => !matchesPost(p, action.payload.post) && !matchesPost(p, actionUri));
                } else if (state.bookmarkedFetched && !state.bookmarkedPosts.some(p => matchesPost(p, action.payload.post) || matchesPost(p, actionUri))) {
                    state.bookmarkedPosts = [
                        {
                            ...action.payload.post,
                            isBookmarked: true,
                            bookmarksCount: resolvedCount,
                            lastUpdated: new Date().toISOString()
                        },
                        ...state.bookmarkedPosts
                    ];
                }
            })
            .addCase(toggleBookmark.rejected, (state: PostsState, action) => {
                const { post: actionPost } = action.meta.arg;
                const actionUri = actionPost.uri || actionPost.id || actionPost.tid || '';
                const truthKey = actionUri.toLowerCase();
                state.actionLoading[actionUri] = false;

                // Rollback global truth
                const existingTruth = state.interactionTruth[truthKey];
                const currentlyBookmarked = existingTruth?.isBookmarked ?? false;
                const rolledBackBookmarked = !currentlyBookmarked;
                const currentCount = existingTruth?.bookmarksCount ?? 0;
                const rolledBackCount = currentlyBookmarked ? Math.max(0, currentCount - 1) : currentCount + 1;
                updateInteractionTruth(state, {
                    ...actionPost,
                    isBookmarked: rolledBackBookmarked,
                    bookmarksCount: rolledBackCount
                }, true);

                // Rollback in arrays
                const updateInArray = (arr: Post[]) => {
                    arr.forEach(p => {
                        recursivelyUpdatePost(p, actionUri, (post) => {
                            const wasBookmarked = post.isBookmarked;
                            post.isBookmarked = !wasBookmarked;
                            post.bookmarksCount = wasBookmarked ? Math.max(0, post.bookmarksCount - 1) : post.bookmarksCount + 1;
                        }, state);
                    });
                };
                updateInArray(state.posts);
                updateInArray(state.discoverPosts);
                updateInArray(state.trendingPosts);
                updateInArray(state.bookmarkedPosts);
                updateInArray(state.threadPosts);

                if (state.bookmarkedFetched) {
                    if (rolledBackBookmarked) {
                        if (!state.bookmarkedPosts.some(p => matchesPost(p, actionPost))) {
                            state.bookmarkedPosts = [
                                { ...actionPost, isBookmarked: true, bookmarksCount: rolledBackCount },
                                ...state.bookmarkedPosts
                            ];
                        }
                    } else {
                        state.bookmarkedPosts = state.bookmarkedPosts.filter(p => !matchesPost(p, actionPost));
                    }
                }
            })
            // Fetch Bookmarked Posts
            .addCase(fetchBookmarkedPosts.pending, (state: PostsState, action: any) => {
                state.bookmarkedLoading = true;
                state.bookmarkedError = null;
            })
            .addCase(fetchBookmarkedPosts.fulfilled, (state: PostsState, action: any) => {
                state.bookmarkedLoading = false;
                state.bookmarkedFetched = true;
                state.bookmarkedError = null;
                const { skip } = action.meta.arg || { skip: 0 };

                if (skip === 0) {
                    const activeInFlightKeys = Object.keys(state.actionLoading)
                        .filter(k => state.actionLoading[k])
                        .map(k => k.toLowerCase());

                    const inFlightBookmarked = state.bookmarkedPosts.filter(existingPost => {
                        const uriK = existingPost.uri?.toLowerCase();
                        const idK = existingPost.id?.toLowerCase();
                        const tidK = existingPost.tid?.toLowerCase();
                        const isMutating = activeInFlightKeys.some(k => k === uriK || k === idK || k === tidK);
                        if (!isMutating) return false;
                        const truth =
                            (uriK ? state.interactionTruth[uriK] : undefined) ||
                            (idK ? state.interactionTruth[idK] : undefined) ||
                            (tidK ? state.interactionTruth[tidK] : undefined);
                        return (truth?.isBookmarked ?? existingPost.isBookmarked) === true
                            && !action.payload.posts.some((sp: Post) => matchesPost(sp, existingPost));
                    });

                    const serverFiltered = action.payload.posts.filter((sp: Post) => {
                        const uriK = sp.uri?.toLowerCase();
                        const idK = sp.id?.toLowerCase();
                        const tidK = sp.tid?.toLowerCase();
                        const isMutating = activeInFlightKeys.some(k => k === uriK || k === idK || k === tidK);
                        if (!isMutating) return true;
                        const truth =
                            (uriK ? state.interactionTruth[uriK] : undefined) ||
                            (idK ? state.interactionTruth[idK] : undefined) ||
                            (tidK ? state.interactionTruth[tidK] : undefined);
                        return truth?.isBookmarked !== false;
                    });

                    state.bookmarkedPosts = [...inFlightBookmarked, ...serverFiltered];
                } else {
                    const existingUris = new Set(state.bookmarkedPosts.map((p: Post) => p.uri));
                    const newPosts = action.payload.posts.filter((p: Post) => !existingUris.has(p.uri));
                    state.bookmarkedPosts = [...state.bookmarkedPosts, ...newPosts];
                }
                syncPostsWithTruth(state, action.payload.posts);
                state.hasMore = action.payload.cursor !== null;
            })
            .addCase(fetchBookmarkedPosts.rejected, (state: PostsState, action) => {
                state.bookmarkedLoading = false;
                state.bookmarkedError = action.payload as string;
            })
            // Fetch Posts By Tag
            .addCase(fetchPostsByTag.pending, (state: PostsState, action: any) => {
                state.isLoading = true;
                const { skip } = action.meta.arg;
                if (skip === 0 || !skip) {
                    state.posts = [];
                    state.lastUserPostsUserId = null;
                    state.lastUserPostsType = null;
                }
            })
            .addCase(fetchPostsByTag.fulfilled, (state: PostsState, action: any) => {
                state.isLoading = false;
                const { skip } = action.meta.arg;
                if (skip === 0 || !skip) {
                    state.posts = action.payload.posts;
                    state.lastUserPostsUserId = null;
                    state.lastUserPostsType = null;
                } else {
                    const existingUris = new Set(state.posts.map((p: Post) => p.uri));
                    const newPosts = action.payload.posts.filter((p: Post) => !existingUris.has(p.uri));
                    state.posts = [...state.posts, ...newPosts];
                }
                syncPostsWithTruth(state, action.payload.posts);
                state.hasMore = action.payload.posts.length > 0;
            })
            .addCase(fetchPostsByTag.rejected, (state: PostsState, action) => {
                state.isLoading = false;
                state.error = action.payload as string;
            })
            // Fetch Posts Search
            .addCase(fetchPostsSearch.pending, (state: PostsState, action: any) => {
                state.isLoading = true;
                const { skip, tab = 'top' } = action.meta.arg;
                if (skip === 0 || !skip) {
                    if (!state.searchPostsByTab) state.searchPostsByTab = {};
                    state.searchPostsByTab[tab] = [];
                    state.posts = []; // legacy sync
                }
            })
            .addCase(fetchPostsSearch.fulfilled, (state: PostsState, action: any) => {
                state.isLoading = false;
                const { skip, tab = 'top' } = action.meta.arg;
                let newPostsCount = 0;

                if (!state.searchPostsByTab) state.searchPostsByTab = {};
                if (!state.searchHasMoreByTab) state.searchHasMoreByTab = {};
                if (!state.searchFetchedByTab) state.searchFetchedByTab = {};

                state.searchFetchedByTab[tab] = true;

                if (skip === 0) {
                    state.searchPostsByTab[tab] = action.payload.posts;
                    state.posts = action.payload.posts; // legacy sync
                    newPostsCount = action.payload.posts.length;
                } else {
                    const existing = state.searchPostsByTab[tab] || [];
                    const existingUris = new Set(existing.map((p: Post) => p.uri));
                    const newPosts = action.payload.posts.filter((p: Post) => !existingUris.has(p.uri));
                    newPostsCount = newPosts.length;
                    state.searchPostsByTab[tab] = [...existing, ...newPosts];
                    state.posts = state.searchPostsByTab[tab]; // legacy sync
                }
                syncPostsWithTruth(state, action.payload.posts);
                state.searchHasMoreByTab[tab] = action.payload.posts.length > 0 && newPostsCount > 0;
                state.hasMore = state.searchHasMoreByTab[tab]; // legacy sync
            })
            .addCase(fetchPostsSearch.rejected, (state: PostsState, action: any) => {
                state.isLoading = false;
                state.error = action.payload as string;
                const { tab = 'top' } = action.meta.arg;
                if (!state.searchFetchedByTab) state.searchFetchedByTab = {};
                state.searchFetchedByTab[tab] = true;
            })
            // Fetch Post Replies
            .addCase(fetchPostReplies.pending, (state: PostsState) => {
                state.isRepliesLoading = true;
            })
            .addCase(fetchPostReplies.fulfilled, (state: PostsState, action: any) => {
                state.isRepliesLoading = false;
                const { posts: fetchedPosts } = action.payload;

                fetchedPosts.forEach((fetchedPost: Post) => {
                    // Deduplicate by URI or ID
                    const index = state.threadPosts.findIndex(p =>
                        (fetchedPost.uri && p.uri === fetchedPost.uri) ||
                        (fetchedPost.id && p.id === fetchedPost.id && fetchedPost.id !== '')
                    );

                    if (index !== -1) {
                        state.threadPosts[index] = mergePostSnapshot(state.threadPosts[index], fetchedPost);
                    } else {
                        // Problem 3 Fix: Apply existing interactionTruth
                        const truth = state.interactionTruth[fetchedPost.uri!];
                        if (truth) {
                            if (truth.isLiked === true) fetchedPost.isLiked = true;
                            if (truth.isReposted === true) fetchedPost.isReposted = true;
                            if (truth.isBookmarked === true) fetchedPost.isBookmarked = true;
                            if (truth.likesCount !== undefined) fetchedPost.likesCount = truth.likesCount;
                            if (truth.repostsCount !== undefined) fetchedPost.repostsCount = truth.repostsCount;
                            if (truth.viewer) fetchedPost.viewer = truth.viewer;
                        }
                        state.threadPosts.push(fetchedPost);
                    }
                });
                syncPostsWithTruth(state, fetchedPosts);
            })
            .addCase(fetchPostReplies.rejected, (state: PostsState, action) => {
                state.isRepliesLoading = false;
                state.error = action.payload as string;
            })
            // Fetch Discover Posts
            .addCase(fetchDiscoverPosts.pending, (state: PostsState, action: any) => {
                state.isLoading = true;
                state.discoverLoading = true;
                const { skip } = action.meta.arg || { skip: 0 };
                if (skip === 0) {
                    state.discoverPosts = [];
                }
            })
            .addCase(fetchDiscoverPosts.fulfilled, (state: PostsState, action: any) => {
                state.isLoading = false;
                state.discoverLoading = false;
                const { skip } = action.meta.arg || { skip: 0 };

                if (skip === 0) {
                    state.discoverPosts = action.payload.posts;
                    state.lastDiscoverFetch = Date.now();
                } else {
                    const existingUris = new Set(state.discoverPosts.map((p: Post) => p.uri));
                    const newPosts = action.payload.posts.filter((p: Post) => !existingUris.has(p.uri));
                    state.discoverPosts = [...state.discoverPosts, ...newPosts];
                }
                syncPostsWithTruth(state, action.payload.posts);
                state.discoverHasMore = action.payload.hasMore;
            })
            .addCase(fetchDiscoverPosts.rejected, (state: PostsState, action) => {
                state.isLoading = false;
                state.discoverLoading = false;
                state.error = action.payload as string;
            })


            .addCase(deletePost.rejected, (state: PostsState, action) => {
                state.isLoading = false;
                state.error = action.payload as string;
            })
            // Update Interaction Settings
            .addCase(updateInteractionSettings.pending, (state: PostsState, action) => {
                state.isLoading = true;
                state.error = null;

                // Optimistic Update
                const { postUri, replyRestriction, allowQuotes } = action.meta.arg;
                const updateInArray = (arr: Post[]) => {
                    arr.forEach(p => {
                        recursivelyUpdatePost(p, postUri, (post) => {
                            post.replyRestriction = replyRestriction;
                            post.allowQuotes = allowQuotes;
                            // Update interaction truth for optimistic update
                            updateInteractionTruth(state, post);
                        }, state);
                    });
                };
                updateInArray(state.posts);
                updateInArray(state.discoverPosts);
                updateInArray(state.trendingPosts);
                updateInArray(state.threadPosts);
            })
            .addCase(updateInteractionSettings.fulfilled, (state: PostsState, action: PayloadAction<{ postUri: string, replyRestriction: string, allowQuotes: boolean }>) => {
                state.isLoading = false;
                const { postUri, replyRestriction, allowQuotes } = action.payload;
                const updateInArray = (arr: Post[]) => {
                    arr.forEach(p => {
                        recursivelyUpdatePost(p, postUri, (post) => {
                            post.replyRestriction = replyRestriction;
                            post.allowQuotes = allowQuotes;
                            // Update interaction truth for each updated post
                            updateInteractionTruth(state, post);
                        }, state);
                    });
                };
                updateInArray(state.posts);
                updateInArray(state.discoverPosts);
                updateInArray(state.trendingPosts);
                updateInArray(state.threadPosts);
            })
            .addCase(updateInteractionSettings.rejected, (state: PostsState, action) => {
                state.isLoading = false;
                state.error = action.payload as string;
                // Note: Rollback logic could be added here if we stored previous state,
                // but for interaction settings, showing an error toast is usually sufficient.
            })
            // Pin Post
            .addCase(pinPost.fulfilled, (state, action) => {
                const pinnedUri = action.payload;
                Object.values(state.interactionTruth).forEach(t => {
                    t.isPinned = false;
                });
                const updatePinned = (arr: Post[]) => {
                    arr.forEach(p => {
                        // For pinning, we clear pinned status for ALL posts first, then set it for the one.
                        p.isPinned = (p.uri === pinnedUri || p.id === pinnedUri || p.tid === pinnedUri);
                        if (p.isPinned) updateInteractionTruth(state, p);
                        if (p.parentPost) recursivelyUpdatePost(p.parentPost, pinnedUri, (post) => { post.isPinned = true; }, state);
                        if (p.quotePost) recursivelyUpdatePost(p.quotePost, pinnedUri, (post) => { post.isPinned = true; }, state);
                    });
                };
                updatePinned(state.posts);
                updatePinned(state.discoverPosts);
                updatePinned(state.trendingPosts);
                updatePinned(state.threadPosts);
                const normKey = pinnedUri?.toLowerCase();
                if (normKey && state.interactionTruth[normKey]) {
                    state.interactionTruth[normKey].isPinned = true;
                }
            })
            // Unpin Post
            .addCase(unpinPost.fulfilled, (state) => {
                Object.values(state.interactionTruth).forEach(t => {
                    t.isPinned = false;
                });
                const clearPinned = (arr: Post[]) => {
                    arr.forEach(p => {
                        p.isPinned = false;
                    });
                };
                clearPinned(state.posts);
                clearPinned(state.discoverPosts);
                clearPinned(state.trendingPosts);
                clearPinned(state.threadPosts);
            })
            // Synchronize Profile Updates
            .addMatcher(
                (action) => action.type.endsWith('/updateProfile/fulfilled'),
                (state: PostsState, action: any) => {
                    const updatedUser = action.payload;
                    if (!updatedUser || !updatedUser.id) return;

                    const updateAuthorInArray = (arr: Post[]) => {
                        arr.forEach(post => {
                            if (userMatchesIdentifier(post.author, updatedUser.id) || userMatchesIdentifier(post.author, updatedUser.did) || userMatchesIdentifier(post.author, updatedUser.handle)) {
                                post.author = { ...post.author, ...updatedUser };
                            }
                            if (post.repostedBy && (userMatchesIdentifier(post.repostedBy, updatedUser.id) || userMatchesIdentifier(post.repostedBy, updatedUser.did) || userMatchesIdentifier(post.repostedBy, updatedUser.handle))) {
                                post.repostedBy = { ...post.repostedBy, ...updatedUser };
                            }
                        });
                    };

                    updateAuthorInArray(state.posts);
                    updateAuthorInArray(state.discoverPosts);
                    updateAuthorInArray(state.trendingPosts);
                    updateAuthorInArray(state.bookmarkedPosts);
                }
            )
            .addMatcher(
                (action) => action.type === 'user/follow/pending',
                (state: PostsState, action: any) => {
                    const identifier = action.meta?.arg as string;
                    if (!identifier) return;

                    applyFollowStateToPosts(state.posts, identifier, true);
                    applyFollowStateToPosts(state.threadPosts, identifier, true);
                    applyFollowStateToPosts(state.discoverPosts, identifier, true);
                    applyFollowStateToPosts(state.trendingPosts, identifier, true);
                    applyFollowStateToPosts(state.bookmarkedPosts, identifier, true);
                }
            )
            .addMatcher(
                (action) => action.type === 'user/follow/fulfilled',
                (state: PostsState, action: any) => {
                    const identifier = action.meta?.arg as string;
                    const followUri = action.payload?.uri as string | undefined;
                    if (!identifier) return;

                    applyFollowStateToPosts(state.posts, identifier, true, followUri);
                    applyFollowStateToPosts(state.threadPosts, identifier, true, followUri);
                    applyFollowStateToPosts(state.discoverPosts, identifier, true, followUri);
                    applyFollowStateToPosts(state.trendingPosts, identifier, true, followUri);
                    applyFollowStateToPosts(state.bookmarkedPosts, identifier, true, followUri);
                }
            )
            .addMatcher(
                (action) => action.type === 'user/follow/rejected',
                (state: PostsState, action: any) => {
                    const identifier = action.meta?.arg as string;
                    if (!identifier) return;

                    applyFollowStateToPosts(state.posts, identifier, false);
                    applyFollowStateToPosts(state.threadPosts, identifier, false);
                    applyFollowStateToPosts(state.discoverPosts, identifier, false);
                    applyFollowStateToPosts(state.trendingPosts, identifier, false);
                    applyFollowStateToPosts(state.bookmarkedPosts, identifier, false);
                }
            )
            .addMatcher(
                (action) => action.type === 'user/unfollow/pending',
                (state: PostsState, action: any) => {
                    const identifier = action.meta?.arg?.userId as string;
                    if (!identifier) return;

                    applyFollowStateToPosts(state.posts, identifier, false);
                    applyFollowStateToPosts(state.threadPosts, identifier, false);
                    applyFollowStateToPosts(state.discoverPosts, identifier, false);
                    applyFollowStateToPosts(state.trendingPosts, identifier, false);
                    applyFollowStateToPosts(state.bookmarkedPosts, identifier, false);
                }
            )
            .addMatcher(
                (action) => action.type === 'user/unfollow/fulfilled',
                (state: PostsState, action: any) => {
                    const identifier = action.meta?.arg?.userId as string;
                    if (!identifier) return;

                    applyFollowStateToPosts(state.posts, identifier, false);
                    applyFollowStateToPosts(state.threadPosts, identifier, false);
                    applyFollowStateToPosts(state.discoverPosts, identifier, false);
                    applyFollowStateToPosts(state.trendingPosts, identifier, false);
                    applyFollowStateToPosts(state.bookmarkedPosts, identifier, false);
                }
            )
            .addMatcher(
                (action) => action.type === 'user/unfollow/rejected',
                (state: PostsState, action: any) => {
                    const identifier = action.meta?.arg?.userId as string;
                    if (!identifier) return;

                    applyFollowStateToPosts(state.posts, identifier, true);
                    applyFollowStateToPosts(state.threadPosts, identifier, true);
                    applyFollowStateToPosts(state.discoverPosts, identifier, true);
                    applyFollowStateToPosts(state.trendingPosts, identifier, true);
                    applyFollowStateToPosts(state.bookmarkedPosts, identifier, true);
                }
            )
            // Interaction Synchronization (Critical for interaction consistency)
            .addMatcher(
                (action) => action.type.endsWith('/fulfilled') && (action.type.includes('toggleLike') || action.type.includes('repostPost') || action.type.includes('toggleBookmark')),
                (state, action: PayloadAction<any>) => {
                    const payload = action.payload;
                    if (!payload || !payload.uri) return;

                    const uriKey = payload.uri.toLowerCase();
                    const existing = state.interactionTruth[uriKey] || {};

                    // Update interaction truth - use ?? to never overwrite a known count with undefined
                    state.interactionTruth[uriKey] = {
                        ...existing,
                        isLiked: payload.isLiked ?? existing.isLiked,
                        likesCount: payload.likesCount ?? existing.likesCount,
                        isReposted: payload.isReposted ?? existing.isReposted,
                        repostsCount: payload.repostsCount ?? existing.repostsCount,
                        isBookmarked: payload.isBookmarked ?? existing.isBookmarked,
                        bookmarksCount: payload.bookmarksCount ?? existing.bookmarksCount,
                    };

                    // Deep update all posts — only update defined fields from payload
                    const updateRecursive = (p: Post) => {
                        if (matchesPost(p, payload)) {
                            if (payload.isLiked !== undefined) p.isLiked = payload.isLiked;
                            if (payload.likesCount !== undefined) p.likesCount = payload.likesCount;
                            if (payload.isReposted !== undefined) p.isReposted = payload.isReposted;
                            if (payload.repostsCount !== undefined) p.repostsCount = payload.repostsCount;
                            if (payload.isBookmarked !== undefined) p.isBookmarked = payload.isBookmarked;
                            if (payload.bookmarksCount !== undefined) p.bookmarksCount = payload.bookmarksCount;
                        }
                        if (p.quotePost) updateRecursive(p.quotePost);
                        if (p.parentPost) updateRecursive(p.parentPost);
                    };

                    state.posts.forEach(updateRecursive);
                    state.threadPosts.forEach(updateRecursive);
                    state.discoverPosts.forEach(updateRecursive);
                    state.trendingPosts.forEach(updateRecursive);
                    state.bookmarkedPosts.forEach(updateRecursive);
                }
            )
            // Cross-slice Interaction Synchronization (Feeds and Lists)
            .addMatcher(
                (action) => action.type.endsWith('/fulfilled') && (
                    action.type.includes('feeds/fetchPosts') ||
                    action.type.includes('feeds/hydratePosts') ||
                    action.type.includes('feeds/fetchFeedPosts') ||
                    action.type.includes('lists/fetchListFeed') ||
                    action.type.includes('posts/fetchTimeline') ||
                    action.type.includes('posts/fetchPostById') ||
                    action.type.includes('posts/fetchUserPosts') ||
                    action.type.includes('posts/fetchBookmarks') ||
                    action.type.includes('posts/fetchByTag') ||
                    action.type.includes('posts/fetchSearch')
                ),
                (state, action: PayloadAction<any>) => {
                    const posts = action.payload?.posts || (Array.isArray(action.payload) ? action.payload : null);
                    if (!posts || !Array.isArray(posts)) return;

                    syncPostsWithTruth(state, posts);
                }
            )
            // RTK Query Sync: sync getReplies results into Redux threadPosts
            .addMatcher(
                (action): action is PayloadAction<{ posts: Post[]; hasMore: boolean }> =>
                    action.type === 'api/executeQuery/fulfilled' &&
                    (action as any).meta?.arg?.endpointName === 'getReplies',
                (state, action) => {
                    const { posts } = action.payload;
                    if (!posts?.length) return;

                    posts.forEach((post: Post) => updateInteractionTruth(state, post));

                    // Merge new posts into threadPosts (deduplicate)
                    const existingUris = new Set(state.threadPosts.map((p: Post) => p.uri || p.id));
                    const newPosts = posts.filter((p: Post) => {
                        const uid = p.uri || p.id;
                        return uid && !existingUris.has(uid);
                    });
                    state.threadPosts = [...state.threadPosts, ...newPosts];
                    state.isRepliesLoading = false;
                }
            )
            // RTK Query Sync: sync getPostDetails results into Redux threadPosts
            .addMatcher(
                (action): action is PayloadAction<{ targetPost: Post | null; allPosts: Post[] }> =>
                    action.type === 'api/executeQuery/fulfilled' &&
                    (action as any).meta?.arg?.endpointName === 'getPostDetails',
                (state, action) => {
                    const posts = action.payload.allPosts;
                    if (!posts?.length) return;

                    posts.forEach((post: Post) => updateInteractionTruth(state, post));

                    const existingUris = new Set(state.threadPosts.map((p: Post) => p.uri || p.id));
                    const newPosts = posts.filter((p: Post) => {
                        const uid = p.uri || p.id;
                        return uid && !existingUris.has(uid);
                    });
                    state.threadPosts = [...state.threadPosts, ...newPosts];
                }
            )
            // Listen for profile updates from authApi to update post authors
            .addMatcher(
                (action): action is any => action.type === 'authApi/executeMutation/fulfilled' && action.meta?.arg?.endpointName === 'updateProfile',
                (state, action) => {
                    const updatedUser = action.payload;
                    if (!updatedUser) return;

                    console.log('[postsSlice] Profile update detected, updating all post authors');

                    const updates = {
                        displayName: updatedUser.displayName,
                        avatarUrl: updatedUser.avatarUrl || updatedUser.avatar,
                        avatar: updatedUser.avatar || updatedUser.avatarUrl,
                        coverImage: updatedUser.coverImage,
                        bio: updatedUser.bio,
                    };

                    // Try all possible identifiers
                    const identifiers = [
                        updatedUser.did,
                        updatedUser.handle,
                        updatedUser.id,
                        updatedUser.username
                    ].filter(Boolean);

                    let totalUpdated = 0;

                    const updatePostAuthor = (post: any, userIdentifier: string) => {
                        if (post.author && userMatchesIdentifier(post.author, userIdentifier)) {
                            post.author = { ...post.author, ...updates };
                            totalUpdated++;
                        }
                        if (post.repostedBy && userMatchesIdentifier(post.repostedBy, userIdentifier)) {
                            post.repostedBy = { ...post.repostedBy, ...updates };
                            totalUpdated++;
                        }
                        if (post.quotePost) updatePostAuthor(post.quotePost, userIdentifier);
                        if (post.parentPost) updatePostAuthor(post.parentPost, userIdentifier);
                    };

                    // Update all post arrays for each identifier
                    identifiers.forEach(identifier => {
                        if (identifier) {
                            state.posts.forEach(post => updatePostAuthor(post, identifier));
                            state.threadPosts.forEach(post => updatePostAuthor(post, identifier));
                            state.discoverPosts.forEach(post => updatePostAuthor(post, identifier));
                            state.trendingPosts.forEach(post => updatePostAuthor(post, identifier));
                            state.bookmarkedPosts.forEach(post => updatePostAuthor(post, identifier));
                            Object.values(state.searchPostsByTab || {}).forEach((posts: any) => {
                                posts.forEach((post: any) => updatePostAuthor(post, identifier));
                            });
                        }
                    });

                    console.log('[postsSlice] Profile update: Updated', totalUpdated, 'author references');
                }
            );
    },
});


export const { clearPosts, clearThreadPosts, updatePostStats, updateUserPostStatus, removePost, receiveNewPost, seedInteractionTruth, applyLocalInteractionStatuses, applyRemoteViewerStates, clearSearchResults, updateAuthorInPosts } = postsSlice.actions;


export default postsSlice.reducer;
