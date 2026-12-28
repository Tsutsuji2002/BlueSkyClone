import { createSlice, PayloadAction } from '@reduxjs/toolkit';
// Modals Slice
import { ModalsState, Post, User } from '../../types';

export interface DeleteConfirmState {
    isOpen: boolean;
    postUri: string | null;
    isListRemoval?: boolean;
    onConfirm?: (() => void) | undefined;
}

interface ExtendedModalsState extends ModalsState {
    createPost: {
        isOpen: boolean;
        initialContent?: string;
        chatMetadata?: {
            participants: any[];
            groupName: string;
            creator?: any;
        };
    };
    deleteConfirm: DeleteConfirmState;
    report: {
        isOpen: boolean;
        subject: { uri?: string, did?: string, cid?: string, type: string } | null;
    };
    authWall: {
        isOpen: boolean;
    };
    mutedWords: {
        isOpen: boolean;
        initialWord?: string;
    };
    sharePostImage: {
        isOpen: boolean;
        post: Post | null;
    };
}

const initialState: ExtendedModalsState = {
    createPost: {
        isOpen: false,
        initialContent: undefined,
        chatMetadata: undefined,
    },
    editProfile: false,
    imageViewer: {
        isOpen: false,
        images: [],
        currentIndex: 0,
    },
    reply: {
        isOpen: false,
        post: null,
    },
    confirmation: {
        isOpen: false,
        title: '',
        message: '',
        onConfirm: undefined,
    },
    mobileMenu: false,
    sharePost: {
        isOpen: false,
        post: null,
    },
    editPost: {
        isOpen: false,
        post: null,
    },
    quote: {
        isOpen: false,
        post: null,
    },
    deleteConfirm: {
        isOpen: false,
        postUri: null,
        onConfirm: undefined,
    },
    report: {
        isOpen: false,
        subject: null,
    },
    authWall: {
        isOpen: false,
    },
    addToList: {
        isOpen: false,
        user: null,
    },
    mutedWords: {
        isOpen: false,
        initialWord: undefined,
    },
    sharePostImage: {
        isOpen: false,
        post: null,
    },
};

const modalsSlice = createSlice({
    name: 'modals',
    initialState,
    reducers: {
        openCreatePost: (state, action: PayloadAction<{ initialContent?: string; chatMetadata?: { participants: any[]; groupName: string; creator?: any } } | undefined>) => {
            state.createPost = {
                isOpen: true,
                initialContent: action.payload?.initialContent,
                chatMetadata: action.payload?.chatMetadata,
            };
        },
        closeCreatePost: (state) => {
            state.createPost = {
                isOpen: false,
                initialContent: undefined,
            };
        },
        openEditProfile: (state) => {
            state.editProfile = true;
        },
        closeEditProfile: (state) => {
            state.editProfile = false;
        },
        openImageViewer: (state, action: PayloadAction<{ images: { url: string; altText?: string }[]; index?: number }>) => {
            state.imageViewer = {
                isOpen: true,
                images: action.payload.images,
                currentIndex: action.payload.index || 0,
            };
        },
        closeImageViewer: (state) => {
            state.imageViewer = {
                isOpen: false,
                images: [],
                currentIndex: 0,
            };
        },
        setImageViewerIndex: (state, action: PayloadAction<number>) => {
            state.imageViewer.currentIndex = action.payload;
        },
        openReply: (state, action: PayloadAction<Post>) => {
            state.reply = {
                isOpen: true,
                post: action.payload,
            };
        },
        closeReply: (state) => {
            state.reply = {
                isOpen: false,
                post: null,
            };
        },
        openConfirmation: (state, action: PayloadAction<{ title: string; message: string }>) => {
            state.confirmation = {
                isOpen: true,
                title: action.payload.title,
                message: action.payload.message,
            };
        },
        closeConfirmation: (state) => {
            state.confirmation = {
                isOpen: false,
                title: '',
                message: '',
                onConfirm: undefined,
            };
        },
        openMobileMenu: (state) => {
            state.mobileMenu = true;
        },
        closeMobileMenu: (state) => {
            state.mobileMenu = false;
        },
        openSharePost: (state, action: PayloadAction<Post>) => {
            state.sharePost = {
                isOpen: true,
                post: action.payload,
            };
        },
        closeSharePost: (state) => {
            state.sharePost = {
                isOpen: false,
                post: null,
            };
            state.sharePostImage = {
                isOpen: false,
                post: null,
            };
        },
        openEditPost: (state, action: PayloadAction<Post>) => {
            state.editPost = {
                isOpen: true,
                post: action.payload,
            };
            state.createPost = { isOpen: true };
        },
        closeEditPost: (state) => {
            state.editPost = {
                isOpen: false,
                post: null,
            };
            state.createPost = { isOpen: false };
        },
        openQuote: (state, action: PayloadAction<Post>) => {
            state.quote = {
                isOpen: true,
                post: action.payload,
            };
            state.createPost = { isOpen: true };
        },
        closeQuote: (state) => {
            state.quote = {
                isOpen: false,
                post: null,
            };
            state.createPost = { isOpen: false };
        },
        openDeleteConfirm: (state, action: PayloadAction<{ postUri: string; isListRemoval?: boolean; onConfirm?: () => void }>) => {
            (state as any).deleteConfirm = {
                isOpen: true,
                postUri: action.payload.postUri,
                isListRemoval: action.payload.isListRemoval,
                onConfirm: action.payload.onConfirm,
            };
        },
        closeDeleteConfirm: (state) => {
            (state as any).deleteConfirm = {
                isOpen: false,
                postUri: null,
                onConfirm: undefined,
            };
        },
        openReport: (state, action: PayloadAction<{ uri?: string, did?: string, cid?: string, type: string }>) => {
            (state as any).report = {
                isOpen: true,
                subject: action.payload,
            };
        },
        closeReport: (state) => {
            (state as any).report = {
                isOpen: false,
                subject: null,
            };
        },
        openAuthWall: (state) => {
            state.authWall = { isOpen: true };
        },
        closeAuthWall: (state) => {
            state.authWall = { isOpen: false };
        },
        openAddToList: (state, action: PayloadAction<User>) => {
            state.addToList = {
                isOpen: true,
                user: action.payload,
            };
        },
        closeAddToList: (state) => {
            state.addToList = {
                isOpen: false,
                user: null,
            };
        },
        openMutedWords: (state, action: PayloadAction<{ initialWord?: string } | undefined>) => {
            state.mutedWords = {
                isOpen: true,
                initialWord: action.payload?.initialWord,
            };
        },
        closeMutedWords: (state) => {
            state.mutedWords = {
                isOpen: false,
                initialWord: undefined,
            };
        },
        openSharePostImage: (state, action: PayloadAction<Post>) => {
            state.sharePostImage = {
                isOpen: true,
                post: action.payload,
            };
        },
        closeSharePostImage: (state) => {
            state.sharePostImage = {
                isOpen: false,
                post: null,
            };
        },
        closeAllModals: (state) => {
            state.createPost = { isOpen: false };
            state.editProfile = false;
            state.imageViewer = {
                isOpen: false,
                images: [],
                currentIndex: 0,
            };
            state.reply = {
                isOpen: false,
                post: null,
            };
            state.confirmation = {
                isOpen: false,
                title: '',
                message: '',
                onConfirm: undefined,
            };
            state.mobileMenu = false;
            state.sharePost = {
                isOpen: false,
                post: null,
            };
            state.sharePostImage = {
                isOpen: false,
                post: null,
            };
            state.editPost = {
                isOpen: false,
                post: null,
            };
            state.quote = {
                isOpen: false,
                post: null,
            };
            state.deleteConfirm = {
                isOpen: false,
                postUri: null,
                onConfirm: undefined,
            };
            state.report = {
                isOpen: false,
                subject: null,
            };
            state.authWall = {
                isOpen: false,
            };
        },
    },
});

export const {
    openCreatePost,
    closeCreatePost,
    openEditProfile,
    closeEditProfile,
    openImageViewer,
    closeImageViewer,
    setImageViewerIndex,
    openReply,
    closeReply,
    openConfirmation,
    closeConfirmation,
    openMobileMenu,
    closeMobileMenu,
    openSharePost,
    closeSharePost,
    openSharePostImage,
    closeSharePostImage,
    openEditPost,
    closeEditPost,
    openQuote,
    closeQuote,
    openDeleteConfirm,
    closeDeleteConfirm,
    openReport,
    closeReport,
    openAuthWall,
    closeAuthWall,
    openAddToList,
    closeAddToList,
    openMutedWords,
    closeMutedWords,
    closeAllModals,
} = modalsSlice.actions;

export default modalsSlice.reducer;
