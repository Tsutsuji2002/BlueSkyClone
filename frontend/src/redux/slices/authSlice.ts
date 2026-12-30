import { createSlice, createAsyncThunk, PayloadAction } from '@reduxjs/toolkit';
import { AuthState, User, UserSettings, LoginFormData, SignUpFormData } from '../../types';
import agent from '../../services/atpAgent';
import { authApi } from '../api/authApi';
import { AccountManager, StoredAccount } from '../../utils/accountManager';
import { setHandshakeSettled } from './userSlice';

const API_URL = process.env.REACT_APP_API_URL || (window.location.hostname === 'localhost' ? 'http://localhost:5000/api' : '/api');
const API_BASE_URL = process.env.REACT_APP_API_URL || '/api';
const SETTINGS_STORAGE_KEY = 'bsky_user_settings';

type AuthSliceState = AuthState & {
    savedAccounts: StoredAccount[];
    pendingSettingsUpdates: number;
    lastSettingsMutationStartedAt: number;
};

/**
 * Helper to normalize image URLs to full URLs
 */
function normalizeImageUrl(url: string | null | undefined): string | undefined {
    if (!url) return undefined;
    if (url.startsWith('http') || url.startsWith('data:') || url.startsWith('blob:')) {
        return url;
    }
    // Relative URL - prepend base URL
    const base = API_BASE_URL.replace('/api', '');
    return `${base}${url.startsWith('/') ? '' : '/'}${url}`;
}

/**
 * Checks if a JWT token is mathematically expired.
 * Does not account for server-side revocation, but provides
 * a good proactive indicator for the UI.
 * Exported for use in components (e.g. LoginPage).
 */
export function isTokenExpired(token?: string): boolean {
    if (!token) return true;
    try {
        const parts = token.split('.');
        if (parts.length !== 3) return false; // Not a JWT, don't proactively expire
        // Decode base64url payload (handles browser/environment encoded characters)
        const base64 = parts[1].replace(/-/g, '+').replace(/_/g, '/');
        const payload = JSON.parse(atob(base64));
        
        if (typeof payload.exp !== 'number') return false; // No exp claim, don't proactively expire

        // exp is in seconds, Date.now() is in ms
        return payload.exp * 1000 < Date.now();
    } catch (e) {
        return false; // Error decoding? Don't proactively expire.
    }
}

/**
 * Normalizes settings from the backend (PascalCase / different field names)
 * to the frontend camelCase UserSettings shape.
 */
function normalizeSettings(raw: any): UserSettings {
    let parsedProviders: string[] = [];
    try {
        if (typeof raw.enabledMediaProviders === 'string') parsedProviders = JSON.parse(raw.enabledMediaProviders);
        else if (typeof raw.EnabledMediaProviders === 'string') parsedProviders = JSON.parse(raw.EnabledMediaProviders);
        else if (Array.isArray(raw.enabledMediaProviders)) parsedProviders = raw.enabledMediaProviders;
        else if (Array.isArray(raw.EnabledMediaProviders)) parsedProviders = raw.EnabledMediaProviders;
    } catch (e) {
        parsedProviders = [];
    }

    return {
        ...raw,
        // Map backend's enableTreeView -> frontend's treeView
        treeView: raw.treeView ?? raw.enableTreeView ?? raw.EnableTreeView ?? false,
        // Map backend's sortReplies (already camelCase) - keep as is
        sortReplies: raw.sortReplies ?? raw.SortReplies ?? 'top',
        // Map backend's enableDiscoverVideo -> frontend's enableVideoDiscover
        enableVideoDiscover: raw.enableVideoDiscover ?? raw.enableDiscoverVideo ?? raw.EnableDiscoverVideo ?? false,
        openTrendingTopics: raw.openTrendingTopics ?? raw.enableTrending ?? raw.EnableTrending ?? true,
        autoplayVideoGif: raw.autoplayVideoGif ?? raw.AutoplayVideoGif ?? true,
        appLanguage: raw.appLanguage ?? raw.AppLanguage ?? 'en',
        themeMode: raw.themeMode ?? raw.ThemeMode ?? 'system',
        showReplies: raw.showReplies ?? raw.ShowReplies ?? true,
        showReposts: raw.showReposts ?? raw.ShowReposts ?? true,
        showQuotePosts: raw.showQuotePosts ?? raw.ShowQuotePosts ?? true,
        showSampleSavedFeeds: raw.showSampleSavedFeeds ?? raw.ShowSampleSavedFeeds ?? false,
        enabledMediaProviders: parsedProviders,
        defaultReplyRestriction: raw.defaultReplyRestriction ?? raw.DefaultReplyRestriction ?? 'anyone',
        defaultAllowQuotes: raw.defaultAllowQuotes ?? raw.DefaultAllowQuotes ?? true,
        logoutVisibility: raw.logoutVisibility ?? raw.LogoutVisibility ?? raw.requireLogoutVisibility ?? raw.RequireLogoutVisibility ?? false,
        hideFromDiscover: raw.hideFromDiscover ?? raw.HideFromDiscover ?? false,

        // Moderation
        enableAdultContent: raw.enableAdultContent ?? raw.EnableAdultContent ?? false,
        adultContentFilter: raw.adultContentFilter ?? raw.AdultContentFilter ?? 'show',
        sexuallyExplicitFilter: raw.sexuallyExplicitFilter ?? raw.SexuallyExplicitFilter ?? 'warn',
        graphicMediaFilter: raw.graphicMediaFilter ?? raw.GraphicMediaFilter ?? 'warn',
        nonSexualNudityFilter: raw.nonSexualNudityFilter ?? raw.NonSexualNudityFilter ?? 'show',

        // Notification master toggles
        notifyLikes: raw.notifyLikes ?? raw.NotifyLikes ?? true,
        notifyReposts: raw.notifyReposts ?? raw.NotifyReposts ?? true,
        notifyFollowers: raw.notifyFollowers ?? raw.NotifyFollowers ?? true,
        notifyReplies: raw.notifyReplies ?? raw.NotifyReplies ?? true,
        notifyMentions: raw.notifyMentions ?? raw.NotifyMentions ?? true,
        notifyQuotes: raw.notifyQuotes ?? raw.NotifyQuotes ?? true,
        notifyActivity: raw.notifyActivity ?? raw.NotifyActivity ?? true,
        notifyLikesOfReposts: raw.notifyLikesOfReposts ?? raw.NotifyLikesOfReposts ?? true,
        notifyRepostsOfReposts: raw.notifyRepostsOfReposts ?? raw.NotifyRepostsOfReposts ?? true,
        notifyOthers: raw.notifyOthers ?? raw.NotifyOthers ?? true,

        // Push notification toggles
        pushNotifyLikes: raw.pushNotifyLikes ?? raw.PushNotifyLikes ?? true,
        pushNotifyReposts: raw.pushNotifyReposts ?? raw.PushNotifyReposts ?? true,
        pushNotifyFollowers: raw.pushNotifyFollowers ?? raw.PushNotifyFollowers ?? true,
        pushNotifyReplies: raw.pushNotifyReplies ?? raw.PushNotifyReplies ?? true,
        pushNotifyMentions: raw.pushNotifyMentions ?? raw.PushNotifyMentions ?? true,
        pushNotifyQuotes: raw.pushNotifyQuotes ?? raw.PushNotifyQuotes ?? true,
        pushNotifyActivity: raw.pushNotifyActivity ?? raw.PushNotifyActivity ?? true,
        pushNotifyLikesOfReposts: raw.pushNotifyLikesOfReposts ?? raw.PushNotifyLikesOfReposts ?? true,
        pushNotifyRepostsOfReposts: raw.pushNotifyRepostsOfReposts ?? raw.PushNotifyRepostsOfReposts ?? true,
        pushNotifyOthers: raw.pushNotifyOthers ?? raw.PushNotifyOthers ?? true,

        // In-app notification toggles
        inAppNotifyLikes: raw.inAppNotifyLikes ?? raw.InAppNotifyLikes ?? true,
        inAppNotifyReposts: raw.inAppNotifyReposts ?? raw.InAppNotifyReposts ?? true,
        inAppNotifyFollowers: raw.inAppNotifyFollowers ?? raw.InAppNotifyFollowers ?? true,
        inAppNotifyReplies: raw.inAppNotifyReplies ?? raw.InAppNotifyReplies ?? true,
        inAppNotifyMentions: raw.inAppNotifyMentions ?? raw.InAppNotifyMentions ?? true,
        inAppNotifyQuotes: raw.inAppNotifyQuotes ?? raw.InAppNotifyQuotes ?? true,
        inAppNotifyActivity: raw.inAppNotifyActivity ?? raw.InAppNotifyActivity ?? true,
        inAppNotifyLikesOfReposts: raw.inAppNotifyLikesOfReposts ?? raw.InAppNotifyLikesOfReposts ?? true,
        inAppNotifyRepostsOfReposts: raw.inAppNotifyRepostsOfReposts ?? raw.InAppNotifyRepostsOfReposts ?? true,
        inAppNotifyOthers: raw.inAppNotifyOthers ?? raw.InAppNotifyOthers ?? true,
        notificationPreferences: raw.notificationPreferences ?? raw.NotificationPreferences ?? undefined,
        enablePostViewCounts: raw.enablePostViewCounts ?? raw.EnablePostViewCounts ?? true,
        enableThreadNumbering: raw.enableThreadNumbering ?? raw.EnableThreadNumbering ?? false
    } as UserSettings;
}

// Removed hydrateAtpSession because the backend handles session via HttpOnly cookies

const initialState: AuthSliceState = (() => {
    let savedAccounts = AccountManager.getAccounts();
    
    const activeId = AccountManager.getActiveAccountId();
    const activeAccount = activeId ? savedAccounts.find(a => a.id === activeId || a.did === activeId) : null;
    
    // Only treat as authenticated if we have a refresh token. 
    // Handshake will handle actual validation.
    const isValidSession = !!activeAccount?.refreshToken;

    // Load local settings as fallback
    let localSettings = null;
    try {
        const stored = localStorage.getItem(SETTINGS_STORAGE_KEY);
        if (stored) {
            localSettings = normalizeSettings(JSON.parse(stored));
        }
    } catch (e) {
        console.warn('[authSlice] Failed to parse local settings:', e);
    }

    return {
        user: (activeAccount && isValidSession) ? {
            id: activeAccount.id,
            did: activeAccount.did,
            handle: activeAccount.handle,
            displayName: activeAccount.displayName,
            avatarUrl: activeAccount.avatar,
            avatar: activeAccount.avatar,
            followersCount: 0, // Fallback
            followingCount: 0,
            postsCount: 0
        } as User : null,
        settings: localSettings,
        isAuthenticated: !!(activeAccount && isValidSession),
        isLoading: !activeAccount,
        isSessionSettled: false, 
        isInitializing: true, // [NEW] Blocking flag for first load
        isReverifying: false, // New flag for background re-verification
        showSyncOverlay: false, // Controls whether the visible overlay appears
        error: null,
        savedAccounts,
        pendingSettingsUpdates: 0,
        lastSettingsMutationStartedAt: 0,
    };
})();

// verifyDomain thunk could also be migrated to RTK Query userApi later
export const verifyDomain = createAsyncThunk(
    'auth/verifyDomain',
    async (handle: string | undefined, { rejectWithValue }) => {
        try {
            const response = await fetch(`${API_URL}/user/verify-domain`, {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json'
                },
                body: JSON.stringify({ handle })
            });
            const data = await response.json().catch(() => ({}));
            if (!response.ok) {
                return rejectWithValue(data.message || `Verification failed (Status: ${response.status})`);
            }
            return data;
        } catch (error: any) {
            return rejectWithValue(error.message || 'Something went wrong');
        }
    }
);


const authSlice = createSlice({
    name: 'auth',
    initialState,
    reducers: {
        updateUser: (state, action: PayloadAction<Partial<User>>) => {
            if (state.user) {
                state.user = { ...state.user, ...action.payload };
            }
        },
        updateSettings: (state, action: PayloadAction<Partial<UserSettings>>) => {
            if (state.settings) {
                state.settings = { ...state.settings, ...action.payload };
            } else {
                // Initialize if null
                state.settings = normalizeSettings(action.payload);
            }
            // Persist to local storage
            localStorage.setItem(SETTINGS_STORAGE_KEY, JSON.stringify(state.settings));
        },
        clearError: (state) => {
            state.error = null;
        },
        stopLoading: (state) => {
            // A failed startup handshake means the cookie/session could not be verified.
            // Keep saved account records, but stop treating the local snapshot as authenticated.
            state.user = null;
            state.settings = null;
            state.isAuthenticated = false;
            state.isLoading = false;
            state.isSessionSettled = true;
            state.isInitializing = false;
        },
        setAuth: (state, action: PayloadAction<{ user: User; settings: any; token: string; refreshToken: string }>) => {
            state.isAuthenticated = true;
            
            // CRITICAL FIX: Normalize avatar/cover URLs just like updateProfile matcher does
            const normalizedAvatar = normalizeImageUrl(action.payload.user.avatarUrl || action.payload.user.avatar);
            const normalizedCover = normalizeImageUrl(action.payload.user.coverImage);
            
            state.user = {
                ...action.payload.user,
                avatarUrl: normalizedAvatar,
                avatar: normalizedAvatar,
                coverImage: normalizedCover,
            };
            const sameUserWhileMutating =
                state.pendingSettingsUpdates > 0 &&
                state.user?.did &&
                state.user.did === action.payload.user?.did;
            if (!sameUserWhileMutating) {
                state.settings = normalizeSettings(action.payload.settings);
                localStorage.setItem(SETTINGS_STORAGE_KEY, JSON.stringify(state.settings));
            }
            state.isLoading = false;
            state.isSessionSettled = true;
            state.isInitializing = false;
            
            // Save to account manager with normalized user data
            AccountManager.saveAccount(state.user, action.payload.token, action.payload.refreshToken);
            AccountManager.setActiveAccount(state.user);
            state.savedAccounts = AccountManager.getAccounts();
            localStorage.removeItem('home_active_tab');
        },
        logout: (state) => {
            // [MULTI-ACCOUNT] Mark the logged-out account as expired (clears its tokens)
            // so it shows as "Logged Out" in the selector. Other saved accounts are untouched.
            if (state.user?.did) {
                AccountManager.clearTokens(state.user.did);
            }
            state.user = null;
            state.settings = null;
            state.isAuthenticated = false;
            state.isLoading = false;
            state.error = null;
            localStorage.removeItem('home_active_tab');
            // Clear active session marker but keep saved accounts list
            AccountManager.clearActiveAccount();
            state.savedAccounts = AccountManager.getAccounts();
            
            // We can't dispatch resetApiState directly here, 
            // but we can rely on components or a middleware to react.
            // Actually, the best way is to do it in the App.tsx or use a listener.
        },
        logoutAll: (state) => {
            // [MULTI-ACCOUNT] Complete global logout — clear all tokens but keep account records
            // This allows users to see their account list and quickly sign back in
            AccountManager.clearAllTokens();
            AccountManager.clearActiveAccount();
            state.user = null;
            state.settings = null;
            state.isAuthenticated = false;
            state.isLoading = false;
            state.error = null;
            localStorage.removeItem('home_active_tab');
            state.savedAccounts = AccountManager.getAccounts();
        },

        removeSavedAccount: (state, action: PayloadAction<string>) => {
            AccountManager.removeAccount(action.payload);
            state.savedAccounts = AccountManager.getAccounts();
        },
        setSessionExpired: (state, action: PayloadAction<string>) => {
            AccountManager.clearTokens(action.payload);
            state.savedAccounts = AccountManager.getAccounts();
        },
        /**
         * Called when the handshake returns 401 (both access + refresh tokens are expired).
         * Unlike logout, this does NOT call the server /auth/logout endpoint since the
         * session cookie is already dead. It just wipes local state and tokens.
         */
        sessionExpiredLogout: (state) => {
            if (state.user?.did) {
                AccountManager.clearTokens(state.user.did);
            }
            AccountManager.clearActiveAccount();
            state.user = null;
            state.settings = null;
            state.isAuthenticated = false;
            state.isLoading = false;
            state.isSessionSettled = true;
            state.isInitializing = false;
            state.error = 'session_expired';
            state.savedAccounts = AccountManager.getAccounts();
        },
        resetSessionStatus: (state) => {
            state.isReverifying = true;
            state.isInitializing = true;
        },
        startBackgroundSync: (state) => {
            state.isReverifying = true;
            state.showSyncOverlay = true;
            // Deliberately does NOT set isInitializing = true
            // so existing content remains visible and feeds continue loading
        },
        startSilentBackgroundSync: (state) => {
            // Like startBackgroundSync but WITHOUT showing the overlay.
            // Used for tab-focus re-verification so feeds don't get blocked or wiped.
            state.isReverifying = true;
            state.showSyncOverlay = false;
        },
        completeReverification: (state) => {
            state.isReverifying = false;
            state.showSyncOverlay = false;
            state.isSessionSettled = true;
            state.isLoading = false;
            state.isInitializing = false;
        }
    },
    extraReducers: (builder) => {
        builder
            // verifyDomain
            .addCase(verifyDomain.fulfilled, (state, action: PayloadAction<User>) => {
                if (action.payload && state.user) {
                    state.user = action.payload;
                }
            })
            // RTK Query Sync
            .addMatcher(authApi.endpoints.getSettings.matchFulfilled, (state, action) => {
                const startedAt = (action.meta as any)?.startedTimeStamp ?? 0;
                if (
                    state.pendingSettingsUpdates > 0 ||
                    (startedAt > 0 && startedAt < state.lastSettingsMutationStartedAt)
                ) {
                    return;
                }
                state.settings = normalizeSettings(action.payload);
                localStorage.setItem(SETTINGS_STORAGE_KEY, JSON.stringify(state.settings));
            })
            .addMatcher(authApi.endpoints.updateSettings.matchPending, (state, action) => {
                state.pendingSettingsUpdates += 1;
                state.lastSettingsMutationStartedAt = (action.meta as any)?.startedTimeStamp || Date.now();
                const patch = action.meta.arg.originalArgs;
                if (patch && state.settings) {
                    const mergedNotifPrefs = patch.notificationPreferences
                        ? {
                            ...(state.settings.notificationPreferences || {}),
                            ...patch.notificationPreferences,
                        }
                        : state.settings.notificationPreferences;
                    state.settings = normalizeSettings({
                        ...state.settings,
                        ...patch,
                        notificationPreferences: mergedNotifPrefs,
                    });
                    localStorage.setItem(SETTINGS_STORAGE_KEY, JSON.stringify(state.settings));
                }
            })
            .addMatcher(authApi.endpoints.updateSettings.matchFulfilled, (state, { payload }) => {
                state.pendingSettingsUpdates = Math.max(0, state.pendingSettingsUpdates - 1);
                if (state.pendingSettingsUpdates === 0) {
                    state.settings = normalizeSettings(payload);
                    localStorage.setItem(SETTINGS_STORAGE_KEY, JSON.stringify(state.settings));
                }
            })
            .addMatcher(authApi.endpoints.updateSettings.matchRejected, (state) => {
                state.pendingSettingsUpdates = Math.max(0, state.pendingSettingsUpdates - 1);
            })
            .addMatcher(authApi.endpoints.updateProfile.matchFulfilled, (state, { payload }) => {
                // Normalize URLs and update user
                if (state.user) {
                    const normalizedAvatar = normalizeImageUrl(payload.avatarUrl || payload.avatar);
                    const normalizedCover = normalizeImageUrl(payload.coverImage);
                    
                    state.user = {
                        ...state.user,
                        ...payload,
                        // Explicitly overwrite nullable pronouns since backend omits null fields (WhenWritingNull)
                        pronouns: payload.pronouns ?? undefined,
                        status: payload.status ?? undefined,
                        avatarUrl: normalizedAvatar,
                        avatar: normalizedAvatar,
                        coverImage: normalizedCover,
                    };
                    
                    // Also update AccountManager for persistence
                    const accounts = AccountManager.getAccounts();
                    const currentAccount = accounts.find(a => a.did === state.user!.did);
                    if (currentAccount) {
                        AccountManager.saveAccount(
                            state.user,
                            currentAccount.accessToken,
                            currentAccount.refreshToken
                        );
                        state.savedAccounts = AccountManager.getAccounts();
                    }
                }
            })
            .addMatcher(authApi.endpoints.setLiveStatus.matchFulfilled, (state, { payload }) => {
                if (state.user) {
                    state.user = {
                        ...state.user,
                        status: payload.status ?? undefined,
                    };
                    const accounts = AccountManager.getAccounts();
                    const currentAccount = accounts.find(a => a.did === state.user!.did);
                    if (currentAccount) {
                        AccountManager.saveAccount(state.user, currentAccount.accessToken, currentAccount.refreshToken);
                        state.savedAccounts = AccountManager.getAccounts();
                    }
                }
            })
            .addMatcher(authApi.endpoints.clearLiveStatus.matchFulfilled, (state) => {
                if (state.user) {
                    state.user = {
                        ...state.user,
                        status: undefined,
                    };
                    const accounts = AccountManager.getAccounts();
                    const currentAccount = accounts.find(a => a.did === state.user!.did);
                    if (currentAccount) {
                        AccountManager.saveAccount(state.user, currentAccount.accessToken, currentAccount.refreshToken);
                        state.savedAccounts = AccountManager.getAccounts();
                    }
                }
            })
            .addMatcher(authApi.endpoints.updateAccount.matchFulfilled, (state, { payload }) => {
                state.user = payload;
            })
            .addMatcher(authApi.endpoints.switchAccount.matchFulfilled, (state, { payload }) => {
                state.isAuthenticated = true;
                state.user = payload.user;
                state.settings = normalizeSettings(payload.settings);
                localStorage.setItem(SETTINGS_STORAGE_KEY, JSON.stringify(state.settings));
                state.isLoading = false;
                state.isSessionSettled = true;
                state.isInitializing = false;
                
                AccountManager.saveAccount(payload.user, payload.token, payload.refreshToken);
                AccountManager.setActiveAccount(payload.user);
                state.savedAccounts = AccountManager.getAccounts();
            });
    },
});

export const { updateUser, updateSettings, clearError, stopLoading, setAuth, logout, logoutAll, removeSavedAccount, setSessionExpired, sessionExpiredLogout, resetSessionStatus, startBackgroundSync, startSilentBackgroundSync, completeReverification } = authSlice.actions;
export default authSlice.reducer;
