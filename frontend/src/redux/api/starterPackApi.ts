import { createApi, fetchBaseQuery } from '@reduxjs/toolkit/query/react';
import { API_BASE_URL } from '../../constants';

export interface StarterPackFeedRef {
    uri: string;
}

export interface StarterPackRecord {
    $type: string;
    name: string;
    description?: string;
    list: string;
    feeds?: StarterPackFeedRef[];
    createdAt: string;
}

export interface StarterPackView {
    uri: string;
    cid: string;
    record: StarterPackRecord;
    creator?: {
        did: string;
        handle: string;
        displayName?: string;
        avatar?: string;
        description?: string;
    };
    list?: {
        uri: string;
        cid: string;
        name: string;
        purpose?: string;
        avatar?: string;
        listItemCount?: number;
    };
    itemCount?: number;
    listItemsSample?: Array<{
        uri: string;
        subject: {
            did: string;
            handle: string;
            displayName?: string;
            avatar?: string;
            description?: string;
            viewer?: {
                following?: string;
                followedBy?: string;
            };
        };
    }>;
    feeds?: Array<{
        uri: string;
        cid: string;
        displayName: string;
        likeCount?: number;
        avatar?: string;
    }>;
    joinedAllTimeCount?: number;
    joinedWeekCount?: number;
    indexedAt?: string;
}

export interface GetActorStarterPacksResponse {
    starterPacks: StarterPackView[];
    cursor?: string;
}

export interface GetStarterPackResponse {
    starterPack: StarterPackView;
}

export interface SearchStarterPacksResponse {
    starterPacks: StarterPackView[];
    cursor?: string;
}

export const starterPackApi = createApi({
    reducerPath: 'starterPackApi',
    baseQuery: fetchBaseQuery({
        baseUrl: `${API_BASE_URL}/starterpack`,
        credentials: 'include',
        prepareHeaders: (headers) => {
            return headers;
        },
    }),
    endpoints: (builder) => ({
        getStarterPack: builder.query<GetStarterPackResponse, { starterPack: string }>({
            query: ({ starterPack }) => `/view?starterPack=${encodeURIComponent(starterPack)}`,
        }),
        getActorStarterPacks: builder.query<GetActorStarterPacksResponse, { actor: string; limit?: number; cursor?: string }>({
            query: ({ actor, limit = 50, cursor }) => {
                let url = `/actor/${encodeURIComponent(actor)}?limit=${limit}`;
                if (cursor) url += `&cursor=${encodeURIComponent(cursor)}`;
                return url;
            },
        }),
        followAllMembers: builder.mutation<{ successCount: number; total: number }, { targetDids: string[] }>({
            query: ({ targetDids }) => ({
                url: '/follow-all',
                method: 'POST',
                body: targetDids,
            }),
        }),
        getListFeed: builder.query<{ feed: any[]; cursor?: string }, { list: string; limit?: number; cursor?: string }>({
            query: ({ list, limit = 30, cursor }) => {
                let url = `/list-feed?list=${encodeURIComponent(list)}&limit=${limit}`;
                if (cursor) url += `&cursor=${encodeURIComponent(cursor)}`;
                return url;
            },
        }),
        getListMembers: builder.query<{ list: any; items: any[]; cursor?: string }, { list: string; limit?: number; cursor?: string }>({
            query: ({ list, limit = 50, cursor }) => {
                let url = `/list-members?list=${encodeURIComponent(list)}&limit=${limit}`;
                if (cursor) url += `&cursor=${encodeURIComponent(cursor)}`;
                return url;
            },
        }),
        getSuggestedStarterPacks: builder.query<{ starterPacks: StarterPackView[] }, { limit?: number }>({
            query: ({ limit = 10 }) => `/suggested?limit=${limit}`,
        }),
        searchStarterPacks: builder.query<SearchStarterPacksResponse, { q: string; limit?: number; cursor?: string }>({
            query: ({ q, limit = 25, cursor }) => {
                let url = `/search?q=${encodeURIComponent(q)}&limit=${limit}`;
                if (cursor) url += `&cursor=${encodeURIComponent(cursor)}`;
                return url;
            },
        }),
    }),
});

export const {
    useGetStarterPackQuery,
    useGetActorStarterPacksQuery,
    useFollowAllMembersMutation,
    useGetListFeedQuery,
    useLazyGetListFeedQuery,
    useGetListMembersQuery,
    useLazyGetListMembersQuery,
    useGetSuggestedStarterPacksQuery,
    useSearchStarterPacksQuery,
    useLazySearchStarterPacksQuery,
} = starterPackApi;


