import { apiSlice } from './apiSlice';
import { Post, PostVersion } from '../../types';
import { mapAtProtoPostToPost } from '../../utils/postMapper';
import { hydrateInteractionsAsync, seedInteractionTruth } from '../slices/postsSlice';

export const postApi = apiSlice.injectEndpoints({
    endpoints: (builder) => ({
        getTimeline: builder.query<{ posts: Post[]; skip: number; hasMore: boolean }, { skip?: number; take?: number; refresh?: boolean }>({
            query: ({ skip = 0, take = 30, refresh = false }) => ({
                url: '/posts/timeline',
                params: { skip, take, refresh: refresh ? 'true' : undefined },
            }),
            transformResponse: (rawPosts: any[]) => {
                const posts = rawPosts.map((p: any) => mapAtProtoPostToPost(p));
                return { posts, skip: 0, hasMore: rawPosts.length >= 30 };
            },
            onQueryStarted: async (arg, { dispatch, queryFulfilled }) => {
                try {
                    const { data } = await queryFulfilled;
                    if (data?.posts?.length) {
                        dispatch((hydrateInteractionsAsync as any)(data.posts));
                    }
                } catch (e) {}
            },
            providesTags: (result) =>
                result
                    ? [
                          ...result.posts.map(({ uri }) => ({ type: 'Post' as const, id: uri })),
                          { type: 'Feed', id: 'TIMELINE' },
                      ]
                    : [{ type: 'Feed', id: 'TIMELINE' }],
        }),
        getUserPosts: builder.query<{ posts: Post[]; cursor: string | null }, { userId: string; type?: string; take?: number; skip?: number; cursor?: string; refresh?: boolean }>({
            query: ({ userId, type, take = 30, skip = 0, cursor, refresh = false }) => ({
                url: `/posts/user/${userId}`,
                params: { type, take, skip, cursor, refresh: refresh ? 'true' : undefined },
            }),
            transformResponse: (data: any) => {
                const rawPosts: any[] = Array.isArray(data) ? data : (data.posts || []);
                const posts = rawPosts.map((p: any) => mapAtProtoPostToPost(p));
                return { posts, cursor: data.cursor || null };
            },
            onQueryStarted: async (arg, { dispatch, queryFulfilled }) => {
                try {
                    const { data } = await queryFulfilled;
                    if (data?.posts?.length) {
                        dispatch((hydrateInteractionsAsync as any)(data.posts));
                    }
                } catch (e) {}
            },
            providesTags: (result) =>
                result
                    ? [
                          ...result.posts.map(({ uri }) => ({ type: 'Post' as const, id: uri })),
                          { type: 'Feed', id: 'USER_POSTS' },
                      ]
                    : [{ type: 'Feed', id: 'USER_POSTS' }],
        }),
        getPostDetails: builder.query<{ targetPost: Post | null; allPosts: Post[] }, { uri: string; handle?: string; take?: number; depth?: number; parentHeight?: number }>({
            query: ({ uri, handle, take = 25, depth = 10, parentHeight = 2 }) => {
                const postId = uri.includes('/') ? uri.split('/').pop()! : uri;
                const isGuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(postId);
                
                if (uri.startsWith('at://') || isGuid) {
                    return { url: '/posts/details', params: { uri, take, depth, parentHeight } };
                } else if (handle && handle !== 'local') {
                    const fullUri = `at://${handle}/app.bsky.feed.post/${postId}`;
                    return { url: '/xrpc/app.bsky.feed.getPostThread', params: { uri: fullUri, depth, parentHeight } };
                } else {
                    return { url: `/posts/tid/${postId}`, params: { take, depth, parentHeight } };
                }
            },
            transformResponse: (data: any) => {
                try {
                    let allPosts: Post[] = [];
                    let targetPost: Post | null = null;
    
                    if (data && data.thread) {
                        const postsMap = new Map<string, Post>();
                        if (data.thread.post) {
                            targetPost = mapAtProtoPostToPost(data.thread.post);
                        }
    
                        const extractPosts = (node: any) => {
                            if (!node) return;
                            if (node.post) {
                                const mapped = mapAtProtoPostToPost(node.post);
                                if (mapped.uri) postsMap.set(mapped.uri, mapped);
                            }
                            if (node.parent) extractPosts(node.parent);
                            if (node.replies && Array.isArray(node.replies)) {
                                node.replies.forEach((r: any) => extractPosts(r));
                            }
                        };
                        extractPosts(data.thread);
                        allPosts = Array.from(postsMap.values());
                    } else {
                        allPosts = Array.isArray(data) ? data.map((p: any) => mapAtProtoPostToPost(p)) : [mapAtProtoPostToPost(data)];
                        targetPost = allPosts[0] || null;
                    }
    
                    // Set initial flags from bsky viewer if available
                    allPosts.forEach(p => {
                        if (p.viewer) {
                            p.isLiked = !!p.viewer.like;
                            p.isReposted = !!p.viewer.repost;
                        }
                    });

                    return { targetPost, allPosts };
                } catch (e) {
                    console.error('[postApi/getPostDetails] transformResponse FAILED:', e);
                    throw e;
                }
            },
            onQueryStarted: async (arg, { dispatch, queryFulfilled }) => {
                try {
                    const { data } = await queryFulfilled;
                    if (data?.allPosts?.length) {
                        dispatch(seedInteractionTruth(data.allPosts));
                        dispatch((hydrateInteractionsAsync as any)(data.allPosts));
                    }
                } catch (e) {}
            },
            providesTags: (result) =>
                result
                    ? [
                          ...result.allPosts.map(({ uri }) => ({ type: 'Post' as const, id: uri })),
                          { type: 'Post', id: 'DETAILS' },
                      ]
                    : [{ type: 'Post', id: 'DETAILS' }],
        }),
        toggleLike: builder.mutation<{ uri: string; isLiked: boolean; likeUri?: string }, { uri: string; cid: string; isLiked: boolean; likeUri?: string }>({
            query: ({ uri, cid, isLiked, likeUri }) => {
                const postId = uri.includes('/') ? uri.split('/').pop()! : uri;
                const params: any = { isLiked };
                if (uri.startsWith('at://')) params.uri = uri;
                if (cid) params.cid = cid;
                if (likeUri) params.likeUri = likeUri;
                return {
                    url: `/posts/${postId}/like`,
                    method: 'POST',
                    params,
                };
            },
            // We'll handle optimistic updates in the components or via onQueryStarted
            invalidatesTags: (result, error, { uri }) => [{ type: 'Post', id: uri }],
        }),
        getReplies: builder.query<{ posts: Post[]; hasMore: boolean }, { postId: string; skip?: number; take?: number }>({
            query: ({ postId, skip = 0, take = 20 }) => ({
                url: '/posts/replies',
                params: { uri: postId, skip, take },
            }),
            transformResponse: (data: any) => {
                const posts: Post[] = Array.isArray(data) ? data : (data.posts || []);
                const hasMore: boolean = Array.isArray(data) ? posts.length >= 20 : (data.hasMore ?? false);
                return { posts, hasMore };
            },
            onQueryStarted: async (arg, { dispatch, queryFulfilled }) => {
                try {
                    const { data } = await queryFulfilled;
                    if (data?.posts?.length) {
                        dispatch((hydrateInteractionsAsync as any)(data.posts));
                    }
                } catch (e) {}
            },
            providesTags: (result) =>
                result
                    ? [...result.posts.map(({ uri }) => ({ type: 'Post' as const, id: uri })), { type: 'Feed', id: 'REPLIES' }]
                    : [{ type: 'Feed', id: 'REPLIES' }],
        }),
        getTrending: builder.query<Post[], void>({
            query: () => '/posts/trending',
            transformResponse: (rawPosts: Post[]) => {
                return rawPosts.map((p: any) => mapAtProtoPostToPost(p));
            },
            onQueryStarted: async (arg, { dispatch, queryFulfilled }) => {
                try {
                    const { data } = await queryFulfilled;
                    if (data?.length) {
                        dispatch((hydrateInteractionsAsync as any)(data));
                    }
                } catch (e) {}
            },
            providesTags: (result) =>
                result
                    ? [...result.map(({ uri }) => ({ type: 'Post' as const, id: uri })), { type: 'Feed', id: 'TRENDING' }]
                    : [{ type: 'Feed', id: 'TRENDING' }],
        }),
        getBookmarks: builder.query<{ posts: Post[]; cursor: string | null }, { skip?: number; take?: number }>({
            query: ({ skip = 0, take = 20 }) => ({
                url: '/posts/bookmarks',
                params: { skip, take },
            }),
            transformResponse: (data: any) => {
                const posts = data.posts.map((p: any) => mapAtProtoPostToPost(p));
                return { posts, cursor: data.cursor || null };
            },
            onQueryStarted: async (arg, { dispatch, queryFulfilled }) => {
                try {
                    const { data } = await queryFulfilled;
                    if (data?.posts?.length) {
                        dispatch((hydrateInteractionsAsync as any)(data.posts));
                    }
                } catch (e) {}
            },
            providesTags: (result) =>
                result
                    ? [...result.posts.map(({ uri }) => ({ type: 'Post' as const, id: uri })), { type: 'Feed', id: 'BOOKMARKS' }]
                    : [{ type: 'Feed', id: 'BOOKMARKS' }],
        }),
        getDiscover: builder.query<{ posts: Post[]; hasMore: boolean }, { skip?: number; take?: number }>({
            query: ({ skip = 0, take = 20 }) => ({
                url: '/posts/discover',
                params: { skip, take },
            }),
            transformResponse: (data: any) => {
                const rawPosts: any[] = Array.isArray(data) ? data : (data.posts || []);
                const posts = rawPosts.map((p: any) => mapAtProtoPostToPost(p));
                const hasMore: boolean = Array.isArray(data) ? posts.length >= 20 : (data.hasMore ?? false);
                return { posts, hasMore };
            },
            onQueryStarted: async (arg, { dispatch, queryFulfilled }) => {
                try {
                    const { data } = await queryFulfilled;
                    if (data?.posts?.length) {
                        dispatch((hydrateInteractionsAsync as any)(data.posts));
                    }
                } catch (e) {}
            },
            providesTags: (result) =>
                result
                    ? [...result.posts.map(({ uri }) => ({ type: 'Post' as const, id: uri })), { type: 'Feed', id: 'DISCOVER' }]
                    : [{ type: 'Feed', id: 'DISCOVER' }],
        }),
        searchPosts: builder.query<{ posts: Post[]; cursor: string | null }, { query: string; skip?: number; take?: number; author?: string; since?: string; until?: string; lang?: string; domain?: string; sort?: string; hasImages?: boolean; hasVideo?: boolean; hasLinks?: boolean }>({
            query: ({ query, skip = 0, take = 20, author, since, until, lang, domain, sort, hasImages, hasVideo, hasLinks }) => ({
                url: '/search/posts',
                params: { q: query, skip, take, author, since, until, lang, domain, sort, hasImages, hasVideo, hasLinks },
            }),
            transformResponse: (rawPosts: any[]) => {
                const posts = rawPosts.map((p: any) => mapAtProtoPostToPost(p));
                return { posts, cursor: null };
            },
            onQueryStarted: async (arg, { dispatch, queryFulfilled }) => {
                try {
                    const { data } = await queryFulfilled;
                    if (data?.posts?.length) {
                        dispatch((hydrateInteractionsAsync as any)(data.posts));
                    }
                } catch (e) {}
            },
            providesTags: (result) =>
                result
                    ? [...result.posts.map(({ uri }) => ({ type: 'Post' as const, id: uri })), { type: 'Feed', id: 'SEARCH' }]
                    : [{ type: 'Feed', id: 'SEARCH' }],
        }),
        repost: builder.mutation<{ uri: string; isReposted: boolean; repostUri?: string }, { uri: string; cid: string; isReposted: boolean; repostUri?: string }>({
            query: ({ uri, isReposted, repostUri }) => {
                const postId = uri.includes('/') ? uri.split('/').pop()! : uri;
                const params: any = { isReposted };
                if (uri.startsWith('at://')) params.uri = uri;
                if (repostUri) params.repostUri = repostUri;
                return {
                    url: `/posts/${postId}/repost`,
                    method: 'POST',
                    params,
                };
            },
            invalidatesTags: (result, error, { uri }) => [{ type: 'Post', id: uri }],
        }),
        deletePost: builder.mutation<string, string>({
            query: (postUri) => {
                const postId = postUri.includes('/') ? postUri.split('/').pop()! : postUri;
                return {
                    url: `/posts/${postId}`,
                    method: 'DELETE',
                    params: { uri: postUri },
                };
            },
            invalidatesTags: (result, error, postUri) => [{ type: 'Post', id: postUri }, { type: 'Feed' }],
            // Optimistic deletion
            async onQueryStarted(postUri, { dispatch, queryFulfilled }) {
                // Optimistically remove from posts slice
                dispatch({ type: 'posts/deleteOptimistic', payload: postUri });
                try {
                    await queryFulfilled;
                } catch {
                    // If deletion fails, we'd need to restore, but we don't have the post data
                    // The UI will refetch and show the post again
                }
            },
        }),
        createPost: builder.mutation<Post, FormData>({
            query: (formData) => ({
                url: '/posts',
                method: 'POST',
                body: formData,
            }),
            invalidatesTags: [{ type: 'Feed', id: 'TIMELINE' }],
        }),
        muteThread: builder.mutation<void, { root: string }>({
            query: ({ root }) => ({
                url: '/xrpc/app.bsky.graph.muteThread',
                method: 'POST',
                body: { root },
            }),
            invalidatesTags: (result, error, { root }) => [{ type: 'Post', id: root }],
        }),
        unmuteThread: builder.mutation<void, { root: string }>({
            query: ({ root }) => ({
                url: '/xrpc/app.bsky.graph.unmuteThread',
                method: 'POST',
                body: { root },
            }),
            invalidatesTags: (result, error, { root }) => [{ type: 'Post', id: root }],
        }),
        getPostVersions: builder.query<{ versions: PostVersion[] }, { uri?: string; postId?: string }>({
            query: ({ uri, postId }) => ({
                url: '/posts/versions',
                params: {
                    ...(uri ? { uri } : {}),
                    ...(postId ? { postId } : {}),
                },
            }),
        }),
    }),
});

export const {
    useGetTimelineQuery,
    useGetUserPostsQuery,
    useGetPostDetailsQuery,
    useToggleLikeMutation,
    useGetRepliesQuery,
    useGetTrendingQuery,
    useGetBookmarksQuery,
    useGetDiscoverQuery,
    useSearchPostsQuery,
    useRepostMutation,
    useDeletePostMutation,
    useCreatePostMutation,
    useMuteThreadMutation,
    useUnmuteThreadMutation,
    useGetPostVersionsQuery,
    useLazyGetPostVersionsQuery,
} = postApi;

