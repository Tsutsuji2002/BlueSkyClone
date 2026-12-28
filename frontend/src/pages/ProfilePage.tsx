import React, { useState, useEffect } from 'react';
import { useParams, useNavigate, useNavigationType } from 'react-router-dom';
import Skeleton from '../components/common/Skeleton';
import { useAppSelector } from '../hooks/useAppSelector';
import { API_BASE_URL } from '../constants';
import { useAppDispatch } from '../hooks/useAppDispatch';
import { fetchUserProfile, followUserAsync, unfollowUserAsync, clearProfile, blockUserAsync, unblockUserAsync, muteUserAsync, unmuteUserAsync, hideRepostsAsync, showRepostsAsync, setActiveProfileTab, profileMatchesIdentifier } from '../redux/slices/userSlice';
import { fetchUserFeeds, clearUserFeeds } from '../redux/slices/feedsSlice';
import { fetchUserLists, clearUserLists } from '../redux/slices/listsSlice';
import { openEditProfile, openCreatePost, openReport, openAuthWall, openAddToList } from '../redux/slices/modalsSlice';
import { useTranslation } from 'react-i18next';
import Avatar from '../components/common/Avatar';
import Button from '../components/common/Button';
import Dropdown, { DropdownItem } from '../components/common/Dropdown';
import { FiArrowLeft, FiMoreHorizontal, FiEdit3, FiLink, FiHeart, FiSearch, FiBellOff, FiUserX, FiMail, FiImage, FiList, FiRss, FiAlertTriangle, FiLock, FiStar, FiEyeOff, FiEye, FiRadio, FiExternalLink } from 'react-icons/fi';
import { BsPatchCheckFill } from 'react-icons/bs';
import ListAvatar from '../components/common/ListAvatar';
import { showToast } from '../redux/slices/toastSlice';
import ConfirmModal from '../components/common/ConfirmModal';
import ProfileTabContent from '../components/profile/ProfileTabContent';
import { clearPosts } from '../redux/slices/postsSlice';
import { startConversation } from '../redux/slices/messagesSlice';
import ProfileSkeleton from '../components/profile/ProfileSkeleton';
import { useScrollRestoration } from '../hooks/useScrollRestoration';
import ProfileImageViewerModal from '../modals/ProfileImageViewerModal';
import GoLiveModal from '../modals/GoLiveModal';
import { isActorLive, getSafeLiveUrl, getLiveDurationRemaining, getLiveDomain } from '../utils/actorStatus';
import { RootState } from '../redux/store';
import LoadingIndicator from '../components/common/LoadingIndicator';
import { useDocumentTitle } from '../hooks/useDocumentTitle';
import { formatHandleText } from '../utils/identity';
import { PROFILE_TABS, COVER_PLACEHOLDER } from '../constants';
import { cn } from '../utils/classNames';
import { formatCount } from '../utils/formatNumber';
import RichText from '../components/common/RichText';
import { getCreatorSupportPlatform, getProfileLinkLabel, getProfileLinkPreviewDomain, normalizeSafeHttpUrl } from '../utils/profileLinks';

import { ListDto } from '../types';

const INITIAL_PROFILE_POSTS_TAKE = 10;
const NEXT_PROFILE_POSTS_TAKE = 14;

const ProfilePage: React.FC = () => {
    const { handle } = useParams<{ handle: string }>();
    const navigate = useNavigate();
    const navType = useNavigationType();
    const dispatch = useAppDispatch();
    const { t } = useTranslation();
    const currentUser = useAppSelector((state: RootState) => state.auth.user);
    const isAuthenticated = useAppSelector((state: RootState) => state.auth.isAuthenticated);
    const profileUser = useAppSelector((state: RootState) => state.user.profile);
    const isProfileLoading = useAppSelector((state: RootState) => state.user.isLoading);
    const profileError = useAppSelector((state: RootState) => state.user.error);
    const userLists = useAppSelector((state: RootState) => state.lists.userLists);
    const isListsLoading = useAppSelector((state: RootState) => state.lists.userListsLoading);

    const userFeeds = useAppSelector((state: RootState) => state.feeds.userFeeds);
    const isUserFeedsLoading = useAppSelector((state: RootState) => state.feeds.userFeedsLoading);
    const pinnedFeedIds = useAppSelector((state: RootState) => state.feeds.pinnedFeedIds);
    const actionLoading = useAppSelector((state: RootState) => state.user.actionLoading);
    const activeProfileTab = useAppSelector((state: RootState) => state.user.activeProfileTab);
    const {
        lastUserPostsFetch,
        lastUserPostsUserId,
        lastUserPostsType,
        posts: reduxPosts,
        isLoading: isPostsLoading,
        hasMore,
        cursor: postCursor
    } = useAppSelector((state: RootState) => state.posts);
    const profileIdentifier = useAppSelector((state: RootState) => state.user.profileIdentifier);

    const activeTab = activeProfileTab || 'posts';

    const sortedPosts = React.useMemo(() => {
        if (activeTab !== 'posts') return reduxPosts;
        const pinned = profileUser?.pinnedPost || reduxPosts.find(p => p.isPinned);
        if (!pinned) return reduxPosts;
        return [pinned, ...reduxPosts.filter(p => (p.uri || p.id) !== (pinned.uri || pinned.id))];
    }, [reduxPosts, activeTab, profileUser?.pinnedPost]);

    const observerTarget = React.useRef(null);
    const [confirmModal, setConfirmModal] = useState<{
        isOpen: boolean;
        type: 'mute' | 'unmute' | 'block' | 'unblock' | null;
    }>({ isOpen: false, type: null });
    const isFetchingRef = React.useRef(false);
    const [showWarn, setShowWarn] = useState(true);
    const [imageZoom, setImageZoom] = useState<{
        isOpen: boolean;
        url: string;
        type: 'avatar' | 'cover';
    }>({ isOpen: false, url: '', type: 'avatar' });
    const [isGoLiveModalOpen, setIsGoLiveModalOpen] = useState(false);
    const [isLiveCardOpen, setIsLiveCardOpen] = useState(false);

    const lastFetchedHandle = React.useRef<string | null>(null);

    useEffect(() => {
        if (!handle) return;

        // Ensure we only fetch if the handle has TRULY changed OR if we have no profile data yet.
        if (lastFetchedHandle.current === handle && profileUser && !profileError) {
            return;
        }

        const isSameProfile = profileMatchesIdentifier(profileUser, handle);
        
        // Skip profile fetch if already loaded, but ALWAYS ensure feeds/lists are fresh
        if (isSameProfile) {
            lastFetchedHandle.current = handle;
            if (handle) {
                // Ensure fresh fetch even if profile is same
                dispatch(fetchUserFeeds(handle));
                dispatch(fetchUserLists(handle));
            }
            return;
        }
        
        // Trigger fresh profile fetch
        lastFetchedHandle.current = handle;
        dispatch(clearProfile());
        dispatch(clearPosts());
        dispatch(clearUserFeeds());
        dispatch(clearUserLists());
        dispatch(setActiveProfileTab('posts'));
        setVisitedTabs(new Set(['posts']));
        setShowWarn(true);
        dispatch(fetchUserProfile(handle)).unwrap().then((profile) => {
            if (profile && profile.user) {
                dispatch(fetchUserFeeds(handle));
                dispatch(fetchUserLists(handle));
            }
        });
    }, [dispatch, handle, currentUser?.did]);

    useEffect(() => {
        if (handle && profileUser?.handle && handle !== profileUser.handle) {
            // If the URL handle is a DID and the profile has a real handle, redirect
            // Ensure the profile matches the requested identifier to avoid stale profile redirects
            if (profileMatchesIdentifier(profileUser, handle)) {
                if (handle.startsWith('did:') && !profileUser.handle.startsWith('did:')) {
                    navigate(`/profile/${profileUser.handle}`, { replace: true });
                }
            }
        }
    }, [handle, profileUser, navigate]);

    const [visitedTabs, setVisitedTabs] = useState<Set<string>>(new Set([activeTab]));

    useEffect(() => {
        if (activeTab && !visitedTabs.has(activeTab)) {
            setVisitedTabs(prev => new Set(prev).add(activeTab));
        }
    }, [activeTab, visitedTabs]);

    // Use unified global scroll restoration for the current tab
    useScrollRestoration(activeTab);

    const handleTabChange = (tabId: string) => {
        dispatch(setActiveProfileTab(tabId));
    };



    const isOwnProfile = React.useMemo(() => {
        if (!currentUser) return false;
        if (profileUser?.did && currentUser.did === profileUser.did) return true;
        if (profileUser?.handle && currentUser.handle?.toLowerCase() === profileUser.handle.toLowerCase()) return true;

        if (handle) {
            const cleanHandle = handle.toLowerCase();
            const cleanUserHandle = currentUser.handle?.toLowerCase();
            const cleanUserDid = currentUser.did?.toLowerCase();

            if (cleanUserHandle && cleanHandle === cleanUserHandle) return true;
            if (cleanUserDid && cleanHandle === cleanUserDid) return true;
            if (cleanHandle === 'me') return true;
        }
        return false;
    }, [currentUser, profileUser, handle]);

    useEffect(() => {
        if (!isOwnProfile && activeTab === 'likes') {
            dispatch(setActiveProfileTab('posts'));
        }
    }, [isOwnProfile, activeTab, dispatch]);

    const visibleTabs = React.useMemo(() => {
        return PROFILE_TABS.filter(tab => {
            if (tab.id === 'likes') {
                return isOwnProfile;
            }
            if (tab.id === 'feeds') {
                return isOwnProfile || (userFeeds && userFeeds.length > 0);
            }
            if (tab.id === 'lists') {
                return isOwnProfile || (userLists && userLists.length > 0);
            }
            if (tab.id === 'starterpacks') {
                // Hide the Starter Packs tab on other profiles if they have no starter packs.
                // ATProto returns associated.starterPacks count in the profile object.
                if (!isOwnProfile) {
                    const count = (profileUser as any)?.associated?.starterPacks ?? (profileUser as any)?.starterPacksCount;
                    return typeof count === 'number' ? count > 0 : true; // default show if unknown
                }
            }
            return true;
        });
    }, [isOwnProfile, userFeeds, userLists, profileUser]);


    // CRITICAL FIX: When viewing own profile, ALWAYS prefer currentUser data
    // currentUser comes from auth state which is updated by handshake
    // profileUser might be stale if fetched before profile update
    const displayProfile = React.useMemo(() => {
        if (!profileUser) return profileUser;
        if (!isOwnProfile || !currentUser) return profileUser;
        
        // For own profile, ALWAYS use currentUser's data (it's the source of truth)
        return {
            ...profileUser,
            // ALWAYS prefer currentUser fields (don't fallback to profileUser)
            avatarUrl: currentUser.avatarUrl,
            avatar: currentUser.avatar,
            coverImage: currentUser.coverImage,
            displayName: currentUser.displayName,
            pronouns: currentUser.pronouns,
            status: currentUser.status,
            bio: currentUser.bio,
            profileLinks: currentUser.profileLinks !== undefined ? currentUser.profileLinks : profileUser.profileLinks,
        };
    }, [profileUser, currentUser, isOwnProfile]);

    // Use displayProfile's cover image or placeholder
    const coverImage = displayProfile?.coverImage || COVER_PLACEHOLDER;

    const ensureAuth = (callback: () => void) => {
        if (!currentUser) {
            dispatch(openAuthWall());
            return;
        }
        callback();
    };

    const handleFollowToggle = async () => {
        ensureAuth(async () => {
            if (!profileUser) return;
            try {
                const followActor = profileUser.did || profileUser.handle || profileUser.id;
                if (profileUser.isFollowing) {
                    if (!profileUser.followingReference) {
                        dispatch(showToast({ message: 'Missing follow reference', type: 'error' }));
                        return;
                    }
                    dispatch(unfollowUserAsync({
                        userId: followActor,
                        followUri: profileUser.followingReference
                    }));
                } else {
                    dispatch(followUserAsync(followActor));
                }
            } catch (error: any) {
                dispatch(showToast({ message: error || 'Failed to update follow status', type: 'error' }));
            }
        });
    };

    const handleBlockToggle = () => {
        if (!profileUser) return;
        setConfirmModal({
            isOpen: true,
            type: profileUser.isBlocking ? 'unblock' : 'block'
        });
    };

    const confirmBlockAction = async () => {
        if (!profileUser) return;
        try {
            if (profileUser.isBlocking) {
                if (!profileUser.blockingReference) {
                    dispatch(showToast({ message: 'Missing block reference', type: 'error' }));
                    return;
                }
                await dispatch(unblockUserAsync({
                    userId: profileUser.id,
                    blockUri: profileUser.blockingReference
                })).unwrap();
                dispatch(showToast({ message: t('profile.unblocked_success'), type: 'success' }));
            } else {
                await dispatch(blockUserAsync(profileUser.id)).unwrap();
                dispatch(showToast({ message: t('profile.blocked_success'), type: 'success' }));
            }
        } catch (error: any) {
            dispatch(showToast({ message: error || 'Failed to update block status', type: 'error' }));
        }
    };

    const handleMuteToggle = () => {
        if (!profileUser) return;
        setConfirmModal({
            isOpen: true,
            type: profileUser.isMuted ? 'unmute' : 'mute'
        });
    };

    const confirmMuteAction = async () => {
        if (!profileUser) return;
        try {
            if (profileUser.isMuted) {
                await dispatch(unmuteUserAsync(profileUser.id)).unwrap();
                dispatch(showToast({ message: t('profile.unmuted_success'), type: 'success' }));
            } else {
                await dispatch(muteUserAsync(profileUser.id)).unwrap();
                dispatch(showToast({ message: t('profile.muted_success'), type: 'success' }));
            }
        } catch (error: any) {
            dispatch(showToast({ message: error || 'Failed to update mute status', type: 'error' }));
        }
    };

    const handleMessageClick = async () => {
        ensureAuth(async () => {
            if (!profileUser) return;
            try {
                // For Bluesky (remote) users, we MUST use DID for the chat proxy to work.
                // For local users, we use their ID (GUID).
                const participantId = profileUser.did || profileUser.id;
                
                if (!participantId) {
                    dispatch(showToast({ message: 'User profile not fully loaded. Please wait.', type: 'error' }));
                    return;
                }

                const conversation = await dispatch(startConversation([participantId])).unwrap();
                navigate(`/messages/${conversation.id}`);
            } catch (error: any) {
                dispatch(showToast({ message: error || 'Failed to start conversation', type: 'error' }));
            }
        });
    };

    const handleHideRepostsToggle = async () => {
        if (!profileUser) return;
        try {
            const targetId = profileUser.did || profileUser.id;
            if (profileUser.isRepostsHidden) {
                await dispatch(showRepostsAsync(targetId)).unwrap();
                dispatch(showToast({ message: t('profile.show_reposts_success', 'Reposts will now appear in your feed'), type: 'success' }));
            } else {
                await dispatch(hideRepostsAsync(targetId)).unwrap();
                dispatch(showToast({ message: t('profile.hide_reposts_success', 'Reposts hidden from your feed'), type: 'success' }));
            }
        } catch (error: any) {
            dispatch(showToast({ message: error || 'Failed to update repost preference', type: 'error' }));
        }
    };

    const dropdownItems: DropdownItem[] = [
        {
            id: 'copy-link',
            label: t('profile.copy_link'),
            icon: <FiLink size={18} />,
            onClick: () => {
                navigator.clipboard.writeText(window.location.href);
                dispatch(showToast({ message: t('common.copied_to_clipboard'), type: 'success' }));
            }
        },
        {
            id: 'search-posts',
            label: t('profile.search_posts'),
            icon: <FiSearch size={18} />,
            onClick: () => {
                console.log('Search posts for @' + profileUser?.handle);
            },
            hasDivider: true
        },
        ...(isOwnProfile ? [
            {
                id: 'go-live',
                label: isActorLive(displayProfile?.status)
                    ? t('live.manage_live', 'Manage live status')
                    : t('live.go_live', 'Go live'),
                icon: <FiRadio size={18} className={isActorLive(displayProfile?.status) ? 'text-[#E11D48]' : undefined} />,
                onClick: () => setIsGoLiveModalOpen(true)
            }
        ] : []),
        ...(!isOwnProfile && isAuthenticated ? [
            {
                id: 'hide-reposts',
                label: profileUser?.isRepostsHidden 
                    ? t('profile.show_reposts', 'Turn on reposts') 
                    : t('profile.hide_reposts', 'Turn off reposts'),
                icon: profileUser?.isRepostsHidden ? <FiEye size={18} /> : <FiEyeOff size={18} />,
                onClick: handleHideRepostsToggle
            },
            {
                id: 'add-to-lists',
                label: t('profile.add_to_lists'),
                icon: <FiList size={18} />,
                onClick: () => {
                    if (profileUser) {
                        dispatch(openAddToList(profileUser));
                    }
                }
            },
            {
                id: 'mute-account',
                label: profileUser?.isMuted ? `${t('profile.unmute')} @${profileUser?.handle}` : `${t('profile.mute')} @${profileUser?.handle}`,
                icon: <FiBellOff size={18} />,
                onClick: handleMuteToggle
            },
            {
                id: 'block-account',
                label: profileUser?.isBlocking ? `${t('profile.unblock')} @${profileUser?.handle}` : `${t('profile.block')} @${profileUser?.handle}`,
                icon: <FiUserX size={18} />,
                onClick: handleBlockToggle,
                danger: !profileUser?.isBlocking
            },
            {
                id: 'report-account',
                label: t('profile.report_account', 'Report account'),
                icon: <FiAlertTriangle size={18} />,
                onClick: () => {
                    if (profileUser?.id) {
                        dispatch(openReport({ did: profileUser.id, type: 'account' }));
                    }
                },
                danger: true
            }
        ] : [])
    ];

    useDocumentTitle(profileUser ? `${profileUser.displayName || profileUser.handle} (@${profileUser.handle})` : '');

    const isStale = profileUser && handle && !profileMatchesIdentifier(profileUser, handle);

    // Logic:
    // 1. If we have a profileUser, render the page.
    // 2. If we have an explicit error (and aren't trying to reload/fetch), render the error UI.
    // 3. Otherwise, render the loading skeleton.

    const isActuallyLoading = isProfileLoading || profileIdentifier === handle;

    // Private profile state
    if (!currentUser && profileError === 'PROFILE_PRIVATE') {
        return (
            <div className="flex flex-col items-center justify-center min-h-[60vh] px-6 text-center">
                <div className="bg-gray-100 dark:bg-dark-surface p-6 rounded-full mb-6">
                    <FiLock size={48} className="text-gray-400 dark:text-gray-500" />
                </div>
                <h2 className="text-2xl font-bold text-gray-900 dark:text-dark-text mb-2">
                    {t('profile.private_account', 'This account is private')}
                </h2>
                <p className="text-gray-500 dark:text-dark-text-secondary mb-6 max-w-sm">
                    {t('profile.private_account_desc', 'Sign in to view this profile.')}
                </p>
                <Button onClick={() => dispatch(openAuthWall())}>
                    {t('auth.sign_in', 'Sign in')}
                </Button>
            </div>
        );
    }

    if (!profileUser) {
        // Only show "not found" if we have an explicit error and are NOT in a loading/pending state
        if (profileError && !isActuallyLoading) {
            return (
                <div className="flex flex-col items-center justify-center min-h-[50vh] px-6 text-center">
                    <h2 className="text-2xl font-bold mb-2">{t('profile.user_not_found')}</h2>
                    <p className="text-gray-500 mb-6">{t('profile.user_not_found_desc')}</p>
                    <Button onClick={() => navigate('/')}>{t('common.go_home')}</Button>
                </div>
            );
        }

        // DEFAULT case: Show loading skeleton (covers mount, navigation, and pending states)
        return <ProfileSkeleton />;
    }

    if (profileUser?.muteInfo?.behavior === 'hide') {
        return (
            <div className="flex flex-col items-center justify-center min-h-[60vh] px-6 text-center">
                <div className="bg-gray-100 dark:bg-dark-surface p-6 rounded-full mb-6">
                    <FiAlertTriangle size={48} className="text-gray-400 dark:text-gray-500" />
                </div>
                <h2 className="text-2xl font-bold text-gray-900 dark:text-dark-text mb-2">
                    {t('profile.content_hidden', 'Content Hidden')}
                </h2>
                <p className="text-gray-500 dark:text-dark-text-secondary mb-6 max-w-sm">
                    {t('profile.content_hidden_desc', 'This profile is hidden based on your content moderation settings.')}
                </p>
                <Button onClick={() => navigate('/moderation')}>
                    {t('settings.content_filters', 'Content Settings')}
                </Button>
            </div>
        );
    }

    if (profileUser?.muteInfo?.behavior === 'warn' && showWarn) {
        return (
            <div className="flex flex-col items-center justify-center min-h-[60vh] px-6 text-center">
                <div className="bg-gray-100 dark:bg-dark-surface p-6 rounded-full mb-6">
                    <FiAlertTriangle size={48} className="text-gray-400 dark:text-gray-500" />
                </div>
                <h2 className="text-2xl font-bold text-gray-900 dark:text-dark-text mb-2">
                    {t('profile.content_warning', 'Content Warning')}
                </h2>
                <p className="text-gray-500 dark:text-dark-text-secondary mb-6 max-w-sm">
                    {t('profile.content_warning_desc', 'This profile has been flagged as containing sensitive content.')}
                </p>
                <div className="flex justify-center gap-4">
                    <Button onClick={() => navigate(-1)} variant="secondary">
                        {t('common.go_back', 'Go Back')}
                    </Button>
                    <Button onClick={() => setShowWarn(false)} variant="primary">
                        {t('common.show_anyway', 'Show Anyway')}
                    </Button>
                </div>
            </div>
        );
    }

    return (
        <>
            <div className="flex flex-col bg-white dark:bg-dark-bg">
                {/* Header/Cover Section */}
                <div className="relative w-full">
                    <div
                        className="h-[150px] w-full bg-gray-200 dark:bg-dark-surface overflow-hidden cursor-pointer"
                        onClick={() => {
                            const banner = coverImage || profileUser?.coverImage;
                            if (banner && banner !== COVER_PLACEHOLDER) {
                                setImageZoom({ isOpen: true, url: banner, type: 'cover' });
                            }
                        }}
                    >
                        {(coverImage || profileUser?.coverImage) ? (
                            <img
                                src={coverImage || profileUser?.coverImage}
                                alt="Cover"
                                className="w-full h-full object-cover"
                            />
                        ) : (
                            <div className="w-full h-full bg-gray-200 dark:bg-dark-surface animate-pulse" />
                        )}
                    </div>

                    <div className="absolute top-[10px] left-[18px] z-20">
                        <button
                            onClick={() => navigate(-1)}
                            className="bg-black/50 hover:bg-black/60 text-white rounded-full w-[31px] h-[31px] transition-colors flex items-center justify-center"
                        >
                            <FiArrowLeft size={18} />
                        </button>
                    </div>

                    {/* Avatar Overlap */}
                    <div className="absolute top-[104px] left-[10px] z-20">
                        <div
                            className={cn(
                                "bg-white dark:bg-dark-bg rounded-full p-[2px] w-[94px] h-[94px] border-2 border-white dark:border-dark-bg shadow-sm cursor-pointer hover:opacity-95 transition-opacity",
                                isActorLive(displayProfile?.status) && "border-transparent"
                            )}
                            onClick={() => {
                                if (isActorLive(displayProfile?.status)) {
                                    setIsLiveCardOpen(true);
                                    return;
                                }
                                const avatar = displayProfile?.avatarUrl || displayProfile?.avatar;
                                if (avatar) {
                                    setImageZoom({ isOpen: true, url: avatar, type: 'avatar' });
                                }
                            }}
                        >
                            <div className="w-[88px] h-[88px] rounded-full bg-gray-50 flex items-center justify-center">
                                <Avatar
                                    key={displayProfile?.avatarUrl || displayProfile?.avatar || 'default'}
                                    src={displayProfile?.avatarUrl || displayProfile?.avatar}
                                    alt={displayProfile?.displayName || 'User'}
                                    size={88}
                                    isLive={isActorLive(displayProfile?.status)}
                                    hasBorder={!isActorLive(displayProfile?.status)}
                                    className="cursor-pointer"
                                />
                            </div>
                        </div>
                    </div>
                </div>

                {/* Profile Info & Actions Section */}
                <div className="w-full p-[12px_16px_8px] overflow-visible">
                    {/* Actions Row (Right Aligned) */}
                    <div className="w-full pl-[108px] flex flex-nowrap items-center justify-end gap-1.5 pb-2 min-h-[42px]">
                        {isOwnProfile ? (
                            <button
                                type="button"
                                onClick={() => dispatch(openEditProfile())}
                                className="flex-shrink-0 bg-[#eff2f6] dark:bg-dark-surface hover:bg-[#e4e7eb] dark:hover:bg-dark-hover text-[#405168] dark:text-dark-text rounded-full px-3.5 py-2 text-[13.1px] font-medium transition-colors cursor-pointer"
                            >
                                {t('profile.edit_profile_title')}
                            </button>
                        ) : (
                            <div className="flex gap-1.5 items-center flex-shrink-0">
                                {!profileUser?.isBlockedBy && (
                                    <>
                                        <button
                                            onClick={handleMessageClick}
                                            className="flex-shrink-0 bg-[#eff2f6] dark:bg-dark-surface hover:bg-[#e4e7eb] dark:hover:bg-dark-hover text-[#405168] dark:text-dark-text rounded-full w-[33px] h-[33px] transition-colors flex items-center justify-center"
                                            title={t('messages.title')}
                                        >
                                            <FiMail size={16} />
                                        </button>
                                        <button
                                            type="button"
                                            onClick={handleFollowToggle}
                                            disabled={profileUser ? (!!actionLoading[profileUser.did || profileUser.handle || profileUser.id] || !!actionLoading[profileUser.id]) : false}
                                            className={cn(
                                                "flex-shrink-0 rounded-full px-4 py-2 text-[13.1px] font-medium transition-colors cursor-pointer",
                                                profileUser?.isFollowing
                                                    ? "bg-[#eff2f6] dark:bg-dark-surface hover:bg-[#e4e7eb] text-[#405168] dark:text-dark-text"
                                                    : "bg-[#006AFF] hover:bg-[#0059E0] text-white"
                                            )}
                                        >
                                            {profileUser?.isFollowing
                                                ? t('profile.following_btn')
                                                : profileUser?.isFollowedBy
                                                    ? t('profile.follow_back', 'Follow back')
                                                    : t('profile.follow')}
                                        </button>
                                    </>
                                )}
                            </div>
                        )}
                        <Dropdown
                            className="flex-shrink-0"
                            trigger={
                                <button className="flex-shrink-0 bg-[#eff2f6] dark:bg-dark-surface hover:bg-[#e4e7eb] dark:hover:bg-dark-hover text-[#405168] dark:text-dark-text rounded-full w-[33px] h-[33px] transition-colors flex items-center justify-center cursor-pointer">
                                    <FiMoreHorizontal size={16} />
                                </button>
                            }
                            items={dropdownItems}
                            align="right"
                        />
                    </div>

                    {/* Name & Handle Section */}
                    <div className="flex flex-col gap-1 pb-2 pt-0.5">
                        <div className="flex items-center gap-1.5 min-w-0">
                            {displayProfile ? (
                                <h1
                                    className="min-w-0 max-w-full truncate text-[30px] font-bold text-gray-900 dark:text-white tracking-[0.25px] leading-[35px]"
                                    title={displayProfile?.displayName || displayProfile?.handle || ''}
                                >
                                    {displayProfile?.displayName || displayProfile?.handle}
                                </h1>
                            ) : (
                                <Skeleton variant="text" width={200} height={35} />
                            )}
                            {profileUser?.isVerified && (
                                <BsPatchCheckFill className="text-blue-500 flex-shrink-0" size={22} />
                            )}
                        </div>
                        {displayProfile ? (
                            <div className="flex flex-wrap items-center gap-x-1.5 gap-y-0.5 max-w-full min-w-0 text-[15px] text-[#405168] dark:text-[#8798B0] leading-[20px]">
                                <span
                                    className="max-w-full truncate"
                                    title={displayProfile?.handle || ''}
                                >
                                    {formatHandleText(displayProfile?.handle)}
                                </span>
                                {displayProfile?.pronouns && (
                                    <span
                                        className="flex-shrink-0 text-[#667B99] dark:text-[#8798B0]"
                                        data-testid="profilePronouns"
                                    >
                                        · {displayProfile.pronouns}
                                    </span>
                                )}
                            </div>
                        ) : (
                            <Skeleton variant="text" width={120} height={20} className="mt-1" />
                        )}
                    </div>

                    {!profileUser?.isBlockedBy && (
                        <>
                            {/* Stats Section */}
                            <div className="flex items-center gap-3 mb-2 text-[15px]">
                                <div className="flex items-center gap-1 cursor-pointer hover:underline" onClick={() => navigate(`/profile/${profileUser?.handle}/followers`)}>
                                    <span className="font-semibold text-gray-900 dark:text-white">{formatCount(profileUser?.followersCount || 0)}</span>
                                    <p className="text-[#405168] dark:text-[#8798B0]">{t('profile.followers')}</p>
                                </div>
                                <div className="flex items-center gap-1 cursor-pointer hover:underline" onClick={() => navigate(`/profile/${profileUser?.handle}/following`)}>
                                    <span className="font-semibold text-gray-900 dark:text-white">{formatCount(profileUser?.followingCount || 0)}</span>
                                    <p className="text-[#405168] dark:text-[#8798B0]">{t('profile.following')}</p>
                                </div>
                                <div className="flex items-center gap-1 cursor-pointer">
                                    <span className="font-semibold text-gray-900 dark:text-white">{formatCount(profileUser?.postsCount || 0)}</span>
                                    <p className="text-[#405168] dark:text-[#8798B0]">{t('profile.posts_stat')}</p>
                                </div>
                            </div>

                            {/* Bio Section */}
                            {displayProfile?.bio && (
                                <div className="mb-3 text-gray-900 dark:text-dark-text text-[15px] leading-normal">
                                    <RichText content={displayProfile.bio} className="whitespace-pre-wrap break-words" />
                                </div>
                            )}

                            {/* Live Now Banner Pill */}
                            {isActorLive(displayProfile?.status) && (
                                <div className="mb-3">
                                    <button
                                        type="button"
                                        onClick={() => setIsLiveCardOpen(true)}
                                        className="inline-flex items-center gap-2 max-w-full px-3 py-1.5 rounded-full bg-[#fff1f2] dark:bg-rose-950/50 border border-[#fecdd3] dark:border-rose-800 hover:bg-[#ffe4e6] dark:hover:bg-rose-950/80 transition-colors cursor-pointer"
                                    >
                                        <span className="inline-flex items-center px-1.5 py-[2px] rounded-[4px] bg-[#E11D48] text-white text-[10px] font-bold uppercase tracking-wider flex-shrink-0">
                                            LIVE
                                        </span>
                                        <span className="text-[13.1px] font-semibold text-[#9f1239] dark:text-rose-200 truncate">
                                            {displayProfile?.status?.title || getLiveDomain(displayProfile?.status?.uri) || t('live.live_now', 'Live now')}
                                        </span>
                                        <FiExternalLink size={13} className="text-[#be123c] dark:text-rose-300 flex-shrink-0" />
                                    </button>
                                </div>
                            )}

                            {/* Profile Links Section */}
                            {displayProfile?.profileLinks && displayProfile.profileLinks.length > 0 && (
                                <div className="flex flex-wrap gap-1.5 mb-3">
                                    {displayProfile.profileLinks.map((link, index) => {
                                        const safeHref = normalizeSafeHttpUrl(link.url);
                                        if (!safeHref) return null;
                                        const supportPlatform = getCreatorSupportPlatform(safeHref);
                                        const label = getProfileLinkLabel(link);
                                        const previewDomain = getProfileLinkPreviewDomain(safeHref);

                                        return (
                                            <div key={`${safeHref}-${index}`} className="relative inline-flex max-w-full group/link">
                                                {/* Hover / Focus Domain Preview Tooltip */}
                                                <div
                                                    role="tooltip"
                                                    className="pointer-events-none invisible opacity-0 group-hover/link:visible group-hover/link:opacity-100 group-focus-within/link:visible group-focus-within/link:opacity-100 transition-opacity duration-150 absolute bottom-full left-1/2 -translate-x-1/2 mb-2 z-40"
                                                >
                                                    <div className="relative bg-white dark:bg-dark-surface text-black dark:text-white text-[13.5px] font-medium leading-[18px] px-3 py-2 rounded-xl shadow-[0_4px_16px_rgba(0,0,0,0.14)] dark:shadow-[0_4px_16px_rgba(0,0,0,0.5)] border border-gray-100 dark:border-dark-border whitespace-nowrap max-w-[260px] truncate">
                                                        {previewDomain}
                                                    </div>
                                                    <div className="w-2.5 h-2.5 bg-white dark:bg-dark-surface border-r border-b border-gray-100 dark:border-dark-border rotate-45 mx-auto -mt-[6px]" />
                                                </div>

                                                <a
                                                    href={safeHref}
                                                    target="_blank"
                                                    rel="me noopener noreferrer"
                                                    aria-label={`Open ${label}`}
                                                    data-testid="profileLinkPill"
                                                    className={cn(
                                                        "inline-flex flex-row items-center justify-start max-w-full rounded-full px-[10px] py-[6px] gap-[5px] transition-colors cursor-pointer no-underline",
                                                        supportPlatform
                                                            ? "bg-[#16a34a] hover:bg-[#15803d] text-white"
                                                            : "bg-[#eff2f6] dark:bg-dark-surface hover:bg-[#e4e7eb] dark:hover:bg-dark-hover text-black dark:text-white"
                                                    )}
                                                >
                                                    <span className="relative flex items-center justify-center w-[17px] h-[17px] -mx-[2px] flex-shrink-0">
                                                        {supportPlatform ? (
                                                            <FiHeart size={15} className="text-white" />
                                                        ) : link.iconUrl ? (
                                                            <img
                                                                src={link.iconUrl}
                                                                alt=""
                                                                className="w-4 h-4 rounded-sm object-cover"
                                                            />
                                                        ) : (
                                                            <svg
                                                                fill="none"
                                                                viewBox="0 0 24 24"
                                                                width="16"
                                                                height="16"
                                                                className="text-[#405168] dark:text-[#8798B0] pointer-events-none"
                                                            >
                                                                <path
                                                                    fill="currentColor"
                                                                    fillRule="evenodd"
                                                                    clipRule="evenodd"
                                                                    d="M4.062 11h2.961c.103-2.204.545-4.218 1.235-5.77a9 9 0 0 1 .188-.399A8 8 0 0 0 4.062 11ZM12 2C6.477 2 2 6.477 2 12s4.477 10 10 10 10-4.477 10-10S17.523 2 12 2Zm0 2c-.227 0-.518.1-.868.432-.354.337-.719.872-1.047 1.61-.561 1.263-.958 2.991-1.06 4.958h5.95c-.102-1.967-.499-3.695-1.06-4.958-.328-.738-.693-1.273-1.047-1.61C12.518 4.099 12.227 4 12 4Zm4.977 7c-.103-2.204-.545-4.218-1.235-5.77a10 10 0 0 0-.188-.399A8 8 0 0 1 19.938 11h-2.961Zm-2.003 2H9.026c.101 1.966.498 3.695 1.06 4.958.327.738.692 1.273 1.046 1.61.35.333.641.432.868.432s.518-.1.868-.432c.354-.337.719-.872 1.047-1.61.561-1.263.958-2.991 1.06-4.958Zm.58 6.169a9 9 0 0 0 .188-.399c.69-1.552 1.132-3.566 1.235-5.77h2.961a8 8 0 0 1-4.384 6.169Zm-7.108 0a10 10 0 0 1-.188-.399c-.69-1.552-1.132-3.566-1.235-5.77H4.062a8 8 0 0 0 4.384 6.169Z"
                                                                />
                                                            </svg>
                                                        )}
                                                    </span>
                                                    <span className="truncate min-w-0 max-w-[240px] text-[13.1px] leading-[17px] tracking-[0.25px] font-medium text-center">
                                                        {label}
                                                    </span>
                                                    <svg
                                                        fill="none"
                                                        viewBox="0 0 24 24"
                                                        width="12"
                                                        height="12"
                                                        className={cn(
                                                            "-ml-[4px] flex-shrink-0",
                                                            supportPlatform ? "text-white" : "text-black dark:text-white"
                                                        )}
                                                    >
                                                        <path
                                                            fill="currentColor"
                                                            fillRule="evenodd"
                                                            clipRule="evenodd"
                                                            d="M8 6a1 1 0 0 1 1-1h9a1 1 0 0 1 1 1v9a1 1 0 1 1-2 0V8.414l-9.793 9.793a1 1 0 0 1-1.414-1.414L15.586 7H9a1 1 0 0 1-1-1Z"
                                                        />
                                                    </svg>
                                                </a>
                                            </div>
                                        );
                                    })}
                                </div>
                            )}
                        </>
                    )}
                </div>
            </div>

            {/* Blocked States */}
            {profileUser?.isBlockedBy ? (
                <div className="flex flex-col items-center justify-center py-20 px-6 text-center bg-white dark:bg-dark-bg min-h-[40vh]">
                    <div className="bg-gray-100 dark:bg-dark-surface p-6 rounded-full mb-6">
                        <FiUserX size={48} className="text-gray-400 dark:text-gray-500" />
                    </div>
                    <h2 className="text-2xl font-bold text-gray-900 dark:text-dark-text mb-2">
                        {profileUser && t('profile.blocked_by', { handle: profileUser.handle })}
                    </h2>
                    <p className="text-gray-500 dark:text-dark-text-secondary max-w-sm">
                        {t('profile.blocked_by_desc')}
                    </p>
                </div>
            ) : profileUser?.isBlocking ? (
                <div className="flex flex-col items-center justify-center py-20 px-6 text-center bg-white dark:bg-dark-bg min-h-[40vh]">
                    <div className="bg-gray-100 dark:bg-dark-surface p-6 rounded-full mb-6">
                        <FiUserX size={48} className="text-gray-400 dark:text-gray-500" />
                    </div>
                    <h2 className="text-2xl font-bold text-gray-900 dark:text-dark-text mb-2">
                        {t('profile.is_blocking_title')}
                    </h2>
                    <p className="text-gray-500 dark:text-dark-text-secondary mb-8 max-w-sm">
                        {t('profile.is_blocking_desc')}
                    </p>
                    <Button
                        variant="danger"
                        onClick={handleBlockToggle}
                        className="rounded-full px-8"
                    >
                        {t('profile.unblock')}
                    </Button>
                </div>
            ) : (
                <>
                    {/* Tabs Selection Section */}
                    <div className="border-b border-gray-100 dark:border-dark-border w-full sticky top-0 bg-white dark:bg-dark-bg z-30">
                        <div className="flex w-full overflow-x-auto no-scrollbar">
                            {visibleTabs.map((tab: { id: string; label: string }, idx: number) => {
                                const tabLabel = t(tab.label, tab.id === 'video' ? 'Videos' : tab.id === 'starterpacks' ? 'Starter Packs' : tab.id);
                                return (
                                    <button
                                        key={tab.id}
                                        type="button"
                                        role="tab"
                                        tabIndex={0}
                                        data-testid={`profilePager-selector-${idx}`}
                                        onClick={() => handleTabChange(tab.id)}
                                        className="flex-1 shrink-0 min-w-max px-3.5 flex justify-center items-center hover:bg-gray-100/50 dark:hover:bg-dark-surface/40 transition-colors cursor-pointer select-none"
                                    >
                                        <div className="relative py-[13px] flex items-center justify-center min-w-0 w-full">
                                            <span
                                                data-testid={`profilePager-${tabLabel}`}
                                                className={cn(
                                                    "text-[15px] leading-[20px] tracking-[0.25px] text-center font-semibold transition-colors whitespace-nowrap px-1",
                                                    activeTab === tab.id
                                                        ? "text-black dark:text-white font-bold"
                                                        : "text-[#536471] dark:text-[#8798B0]"
                                                )}
                                            >
                                                {tabLabel}
                                            </span>
                                            {activeTab === tab.id && (
                                                <div
                                                    className="absolute bottom-0 left-0 right-0 h-[3px] rounded-full"
                                                    style={{ backgroundColor: "rgb(0, 106, 255)" }}
                                                />
                                            )}
                                        </div>
                                    </button>
                                );
                            })}
                        </div>
                    </div>

                    {/* Content Section — only render tabs that are visible */}
                    <div className="flex-1 bg-white dark:bg-dark-bg min-h-screen">
                        {visibleTabs.map((tab: any) => {
                            if (!visitedTabs.has(tab.id)) return null;
                            return (
                                <div 
                                    key={tab.id} 
                                    hidden={activeTab !== tab.id}
                                    style={{ display: activeTab === tab.id ? 'block' : 'none' }}
                                >
                                    <ProfileTabContent 
                                        userId={profileUser?.did || handle!}
                                        type={tab.id}
                                        isOwnProfile={isOwnProfile}
                                        isActive={activeTab === tab.id}
                                    />
                                </div>
                            );
                        })}
                    </div>
                </>
            )}


            <ConfirmModal
                isOpen={confirmModal.isOpen}
                onClose={() => setConfirmModal({ ...confirmModal, isOpen: false })}
                onConfirm={() => {
                    if (confirmModal.type === 'block' || confirmModal.type === 'unblock') {
                        confirmBlockAction();
                    } else if (confirmModal.type === 'mute' || confirmModal.type === 'unmute') {
                        confirmMuteAction();
                    }
                }}
                title={t(`profile.${confirmModal.type}`)}
                message={t(`moderation.${confirmModal.type}_confirm`, { name: profileUser?.displayName || profileUser?.handle || '' })}
                confirmLabel={t(`profile.${confirmModal.type}`)}
                variant={confirmModal.type === 'block' || confirmModal.type === 'mute' ? 'danger' : 'primary'}
            />

            <ProfileImageViewerModal
                isOpen={imageZoom.isOpen}
                onClose={() => setImageZoom((prev) => ({ ...prev, isOpen: false }))}
                imageUrl={imageZoom.url}
                type={imageZoom.type}
            />

            <GoLiveModal
                isOpen={isGoLiveModalOpen}
                onClose={() => setIsGoLiveModalOpen(false)}
                currentStatus={displayProfile?.status}
            />

            {isLiveCardOpen && isActorLive(displayProfile?.status) && (() => {
                const liveStatus = displayProfile!.status!;
                const safeLiveUrl = getSafeLiveUrl(liveStatus);
                const liveDomain = getLiveDomain(liveStatus.uri);
                const remaining = getLiveDurationRemaining(liveStatus.expiresAt);
                return (
                    <div
                        className="fixed inset-0 z-[70] flex items-center justify-center p-5 bg-black/70 animate-in fade-in duration-150"
                        onClick={() => setIsLiveCardOpen(false)}
                    >
                        <div
                            role="dialog"
                            aria-modal="true"
                            aria-label={t('live.live_now', 'Live now')}
                            onClick={(e) => e.stopPropagation()}
                            className="w-full max-w-[420px] rounded-[20px] overflow-hidden border border-[#c0cad8] dark:border-dark-border bg-white dark:bg-dark-bg shadow-2xl"
                        >
                            {liveStatus.thumb && (
                                <div className="relative h-44 w-full bg-gray-900">
                                    <img
                                        src={liveStatus.thumb}
                                        alt={liveStatus.title || 'Live stream'}
                                        className="w-full h-full object-cover"
                                        referrerPolicy="no-referrer"
                                    />
                                    <span className="absolute top-3 left-3 inline-flex items-center px-2 py-0.5 rounded-[4px] bg-[#E11D48] text-white text-[11px] font-bold uppercase tracking-wider shadow">
                                        LIVE
                                    </span>
                                </div>
                            )}
                            <div className="p-5 flex flex-col gap-3">
                                <div className="flex items-start justify-between gap-3">
                                    <div className="min-w-0">
                                        {!liveStatus.thumb && (
                                            <span className="inline-flex items-center px-2 py-0.5 rounded-[4px] bg-[#E11D48] text-white text-[10px] font-bold uppercase tracking-wider mb-2">
                                                LIVE
                                            </span>
                                        )}
                                        <h3 className="text-[18px] font-bold text-gray-900 dark:text-white leading-snug break-words">
                                            {liveStatus.title || t('live.live_now', 'Live now')}
                                        </h3>
                                        <p className="text-[13.5px] text-[#405168] dark:text-[#8798B0] mt-0.5">
                                            {liveDomain ? liveDomain : ''}
                                            {liveDomain && remaining ? ' · ' : ''}
                                            {remaining || ''}
                                        </p>
                                    </div>
                                </div>

                                {liveStatus.description && (
                                    <p className="text-[14px] text-gray-700 dark:text-dark-text-secondary line-clamp-3">
                                        {liveStatus.description}
                                    </p>
                                )}

                                <div className="flex flex-col gap-2 pt-2">
                                    {safeLiveUrl && (
                                        <a
                                            href={safeLiveUrl}
                                            target="_blank"
                                            rel="noopener noreferrer"
                                            onClick={() => setIsLiveCardOpen(false)}
                                            className="w-full inline-flex items-center justify-center gap-2 rounded-full py-2.5 px-5 bg-[#E11D48] hover:bg-[#be123c] text-white font-semibold text-[15px] transition-colors no-underline"
                                        >
                                            {t('live.open_stream', 'Open stream')}
                                            <FiExternalLink size={16} />
                                        </a>
                                    )}
                                    {isOwnProfile && (
                                        <button
                                            type="button"
                                            onClick={() => {
                                                setIsLiveCardOpen(false);
                                                setIsGoLiveModalOpen(true);
                                            }}
                                            className="w-full inline-flex items-center justify-center rounded-full py-2.5 px-5 bg-[#eff2f6] dark:bg-dark-surface hover:bg-[#e4e7eb] dark:hover:bg-dark-hover text-[#232e3e] dark:text-dark-text font-medium text-[14.5px] transition-colors cursor-pointer"
                                        >
                                            {t('live.manage_live', 'Manage live status')}
                                        </button>
                                    )}
                                    <button
                                        type="button"
                                        onClick={() => setIsLiveCardOpen(false)}
                                        className="w-full inline-flex items-center justify-center rounded-full py-2 px-5 text-[#405168] dark:text-dark-text-secondary hover:bg-gray-100 dark:hover:bg-dark-surface font-medium text-[14px] transition-colors cursor-pointer"
                                    >
                                        {t('common.cancel', 'Close')}
                                    </button>
                                </div>
                            </div>
                        </div>
                    </div>
                );
            })()}
        </>
    );
};

export default ProfilePage;
