import { apiSlice } from './apiSlice';
import { PostDraft, SaveDraftPayload } from '../../types';

export interface DraftListResponse {
    drafts: PostDraft[];
    cursor?: string;
}

export const draftsApi = apiSlice.injectEndpoints({
    endpoints: (builder) => ({
        getDrafts: builder.query<DraftListResponse, { limit?: number; cursor?: string } | void>({
            query: (params) => {
                const limit = params && typeof params === 'object' && params.limit ? params.limit : 50;
                const cursor = params && typeof params === 'object' ? params.cursor : undefined;
                const query = new URLSearchParams({ limit: String(limit) });
                if (cursor) query.set('cursor', cursor);
                return `/drafts?${query.toString()}`;
            },
            providesTags: ['Drafts'],
        }),
        createDraft: builder.mutation<PostDraft, SaveDraftPayload>({
            query: (body) => ({
                url: '/drafts',
                method: 'POST',
                body,
            }),
            invalidatesTags: ['Drafts'],
        }),
        updateDraft: builder.mutation<PostDraft, { id: string; body: SaveDraftPayload }>({
            query: ({ id, body }) => ({
                url: `/drafts/${encodeURIComponent(id)}`,
                method: 'PUT',
                body,
            }),
            invalidatesTags: ['Drafts'],
        }),
        deleteDraft: builder.mutation<void, string>({
            query: (id) => ({
                url: `/drafts/${encodeURIComponent(id)}`,
                method: 'DELETE',
            }),
            invalidatesTags: ['Drafts'],
        }),
    }),
});

export const {
    useGetDraftsQuery,
    useLazyGetDraftsQuery,
    useCreateDraftMutation,
    useUpdateDraftMutation,
    useDeleteDraftMutation,
} = draftsApi;
