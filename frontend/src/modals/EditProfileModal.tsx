import React, { useState, useEffect, useRef, useMemo } from 'react';
import { createPortal } from 'react-dom';
import { FiCamera, FiX, FiHeart } from 'react-icons/fi';
import { useAppSelector } from '../hooks/useAppSelector';
import { useAppDispatch } from '../hooks/useAppDispatch';
import { closeEditProfile } from '../redux/slices/modalsSlice';
import { useUpdateProfileMutation } from '../redux/api/authApi';
import { updateProfileLocal } from '../redux/slices/userSlice';
import { updateAuthorInPosts } from '../redux/slices/postsSlice';
import { showToast } from '../redux/slices/toastSlice';
import { useTranslation } from 'react-i18next';
import Dropdown from '../components/common/Dropdown';
import ImageEditorModal from '../components/common/ImageEditorModal';
import { API_BASE_URL, AVATAR_PLACEHOLDER, COVER_PLACEHOLDER } from '../constants';
import { RootState } from '../redux/store';
import { readFileAsDataUrl } from '../utils/imageCrop';
import { ProfileLink } from '../types';
import {
    MAX_PROFILE_LINKS,
    MAX_PROFILE_LINK_TITLE_LENGTH,
    getCreatorSupportPlatform,
    getProfileLinkLabel,
    normalizeSafeHttpUrl,
} from '../utils/profileLinks';
import {
    MAX_PRONOUNS_BYTES,
    MAX_PRONOUNS_GRAPHEMES,
    PRONOUN_PRESETS,
    isPronounPresetActive,
    togglePronounPreset,
    validatePronouns,
} from '../utils/pronouns';

type CropTarget = 'cover' | 'avatar';

interface PendingCrop {
    target: CropTarget;
    src: string;
    fileName: string;
    mimeType: string;
}

const CameraIcon: React.FC<{ className?: string }> = ({ className }) => (
    <svg fill="none" viewBox="0 0 24 24" width="14" height="14" className={className} style={{ pointerEvents: 'none' }}>
        <path
            fill="currentColor"
            fillRule="evenodd"
            clipRule="evenodd"
            d="M8.371 3.89A2 2 0 0 1 10.035 3h3.93a2 2 0 0 1 1.664.89L17.035 6H20a2 2 0 0 1 2 2v11a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h2.965L8.37 3.89ZM12 9a3.5 3.5 0 1 0 0 7 3.5 3.5 0 0 0 0-7Z"
        />
    </svg>
);

const PlusIcon: React.FC<{ className?: string }> = ({ className }) => (
    <svg fill="none" viewBox="0 0 24 24" width="16" height="16" className={className} style={{ pointerEvents: 'none' }}>
        <path
            fill="currentColor"
            fillRule="evenodd"
            clipRule="evenodd"
            d="M12 6a1 1 0 0 1 1 1v4h4a1 1 0 1 1 0 2h-4v4a1 1 0 1 1-2 0v-4H7a1 1 0 1 1 0-2h4V7a1 1 0 0 1 1-1Z"
        />
    </svg>
);

const GlobeIcon: React.FC<{ className?: string }> = ({ className }) => (
    <svg fill="none" viewBox="0 0 24 24" width="16" height="16" className={className} style={{ pointerEvents: 'none' }}>
        <path
            fill="currentColor"
            fillRule="evenodd"
            clipRule="evenodd"
            d="M4.062 11h2.961c.103-2.204.545-4.218 1.235-5.77a9 9 0 0 1 .188-.399A8 8 0 0 0 4.062 11ZM12 2C6.477 2 2 6.477 2 12s4.477 10 10 10 10-4.477 10-10S17.523 2 12 2Zm0 2c-.227 0-.518.1-.868.432-.354.337-.719.872-1.047 1.61-.561 1.263-.958 2.991-1.06 4.958h5.95c-.102-1.967-.499-3.695-1.06-4.958-.328-.738-.693-1.273-1.047-1.61C12.518 4.099 12.227 4 12 4Zm4.977 7c-.103-2.204-.545-4.218-1.235-5.77a10 10 0 0 0-.188-.399A8 8 0 0 1 19.938 11h-2.961Zm-2.003 2H9.026c.101 1.966.498 3.695 1.06 4.958.327.738.692 1.273 1.046 1.61.35.333.641.432.868.432s.518-.1.868-.432c.354-.337.719-.872 1.047-1.61.561-1.263.958-2.991 1.06-4.958Zm.58 6.169a9 9 0 0 0 .188-.399c.69-1.552 1.132-3.566 1.235-5.77h2.961a8 8 0 0 1-4.384 6.169Zm-7.108 0a10 10 0 0 1-.188-.399c-.69-1.552-1.132-3.566-1.235-5.77H4.062a8 8 0 0 0 4.384 6.169Z"
        />
    </svg>
);

const GripDotsIcon: React.FC<{ className?: string }> = ({ className }) => (
    <svg fill="none" viewBox="0 0 24 24" width="14" height="14" className={className} style={{ pointerEvents: 'none' }}>
        <path
            fill="currentColor"
            fillRule="evenodd"
            clipRule="evenodd"
            d="M9 17a2 2 0 1 1 0 4 2 2 0 0 1 0-4Zm6 0a2 2 0 1 1 0 4 2 2 0 0 1 0-4Zm-6-7a2 2 0 1 1 0 4 2 2 0 0 1 0-4Zm6 0a2 2 0 1 1 0 4 2 2 0 0 1 0-4ZM9 3a2 2 0 1 1 0 4 2 2 0 0 1 0-4Zm6 0a2 2 0 1 1 0 4 2 2 0 0 1 0-4Z"
        />
    </svg>
);

const CloseIcon: React.FC<{ className?: string }> = ({ className }) => (
    <svg fill="none" viewBox="0 0 24 24" width="16" height="16" className={className} style={{ pointerEvents: 'none' }}>
        <path
            fill="currentColor"
            fillRule="evenodd"
            clipRule="evenodd"
            d="M4.293 4.293a1 1 0 0 1 1.414 0L12 10.586l6.293-6.293a1 1 0 1 1 1.414 1.414L13.414 12l6.293 6.293a1 1 0 0 1-1.414 1.414L12 13.414l-6.293 6.293a1 1 0 0 1-1.414-1.414L10.586 12 4.293 5.707a1 1 0 0 1 0-1.414Z"
        />
    </svg>
);

const LinkIcon: React.FC<{ className?: string }> = ({ className }) => (
    <svg fill="none" viewBox="0 0 24 24" width="20" height="20" className={className} style={{ pointerEvents: 'none', flexShrink: 0 }}>
        <path
            fill="currentColor"
            fillRule="evenodd"
            clipRule="evenodd"
            d="M18.535 5.465a5.003 5.003 0 0 0-7.076 0l-.005.005-.752.742a1 1 0 1 1-1.404-1.424l.749-.74a7.003 7.003 0 0 1 9.904 9.905l-.002.003-.737.746a1 1 0 1 1-1.424-1.404l.747-.757a5.003 5.003 0 0 0 0-7.076ZM6.202 9.288a1 1 0 0 1 .01 1.414l-.747.757a5.003 5.003 0 1 0 7.076 7.076l.005-.005.752-.742a1 1 0 1 1 1.404 1.424l-.746.737-.003.002a7.003 7.003 0 0 1-9.904-9.904l.74-.75a1 1 0 0 1 1.413-.009Zm8.505.005a1 1 0 0 1 0 1.414l-4 4a1 1 0 0 1-1.414-1.414l4-4a1 1 0 0 1 1.414 0Z"
        />
    </svg>
);

const serializeLinks = (links: ProfileLink[]): string =>
    JSON.stringify(
        links.map((l) => ({
            url: (l.url || '').trim(),
            title: (l.title || '').trim(),
        }))
    );

const EditProfileModal: React.FC = () => {
    const { t } = useTranslation();
    const dispatch = useAppDispatch();
    const { editProfile } = useAppSelector((state: RootState) => state.modals);
    const currentUser = useAppSelector((state: RootState) => state.auth.user);
    const [updateProfileMutation, { isLoading: isMutationSaving }] = useUpdateProfileMutation();

    const [displayName, setDisplayName] = useState('');
    const [pronouns, setPronouns] = useState('');
    const [description, setDescription] = useState('');
    const [profileLinks, setProfileLinks] = useState<ProfileLink[]>([]);
    const [coverImage, setCoverImage] = useState('');
    const [avatarImage, setAvatarImage] = useState('');
    const [coverFile, setCoverFile] = useState<File | null>(null);
    const [avatarFile, setAvatarFile] = useState<File | null>(null);
    const [removeCover, setRemoveCover] = useState(false);
    const [removeAvatar, setRemoveAvatar] = useState(false);
    const [pendingCrop, setPendingCrop] = useState<PendingCrop | null>(null);

    // Sub-modal state for Pronouns
    const [isPronounsModalOpen, setIsPronounsModalOpen] = useState(false);
    const [pronounsDraft, setPronounsDraft] = useState('');

    // Sub-modal state for Links
    const [isLinkModalOpen, setIsLinkModalOpen] = useState(false);
    const [editingLinkIndex, setEditingLinkIndex] = useState<number | null>(null);
    const [linkUrlDraft, setLinkUrlDraft] = useState('');
    const [linkTitleDraft, setLinkTitleDraft] = useState('');
    const [showSupportSites, setShowSupportSites] = useState(false);

    // Drag-and-drop state for link pills
    const [draggedLinkIndex, setDraggedLinkIndex] = useState<number | null>(null);
    const [dragOverLinkIndex, setDragOverLinkIndex] = useState<number | null>(null);

    const objectUrlsRef = useRef<{ cover: string | null; avatar: string | null }>({ cover: null, avatar: null });
    const coverInputRef = useRef<HTMLInputElement>(null);
    const avatarInputRef = useRef<HTMLInputElement>(null);

    // Baseline snapshot for Save button dirty detection
    const initialSnapshot = useMemo(() => {
        if (!currentUser) {
            return { displayName: '', bio: '', pronouns: '', links: '[]' };
        }
        const links: ProfileLink[] = Array.isArray(currentUser.profileLinks)
            ? currentUser.profileLinks.map((link) => ({
                  url: link.url || '',
                  title: link.title || '',
                  iconUrl: link.iconUrl,
              }))
            : [];
        return {
            displayName: currentUser.displayName || '',
            bio: currentUser.bio || '',
            pronouns: currentUser.pronouns || '',
            links: serializeLinks(links),
        };
    }, [currentUser]);

    useEffect(() => {
        if (editProfile && currentUser) {
            setDisplayName(currentUser.displayName || '');
            setPronouns(currentUser.pronouns || '');
            setDescription(currentUser.bio || '');
            setProfileLinks(
                Array.isArray(currentUser.profileLinks)
                    ? currentUser.profileLinks.map((link) => ({
                          url: link.url || '',
                          title: link.title || '',
                          iconUrl: link.iconUrl,
                      }))
                    : []
            );
            setAvatarImage(currentUser.avatarUrl || currentUser.avatar || '');
            setCoverImage(currentUser.coverImage || '');
            setRemoveCover(false);
            setRemoveAvatar(false);
            setCoverFile(null);
            setAvatarFile(null);
            setPendingCrop(null);
            setIsPronounsModalOpen(false);
            setIsLinkModalOpen(false);
            setEditingLinkIndex(null);
            setShowSupportSites(false);
        }
    }, [currentUser, editProfile]);

    useEffect(() => {
        const objectUrls = objectUrlsRef.current;
        return () => {
            Object.values(objectUrls).forEach((url) => {
                if (url?.startsWith('blob:')) {
                    URL.revokeObjectURL(url);
                }
            });
        };
    }, []);

    useEffect(() => {
        if (!editProfile) return;
        const onKeyDown = (e: KeyboardEvent) => {
            if (e.key === 'Escape') {
                if (isLinkModalOpen) {
                    setIsLinkModalOpen(false);
                } else if (isPronounsModalOpen) {
                    setIsPronounsModalOpen(false);
                } else if (!pendingCrop) {
                    dispatch(closeEditProfile());
                }
            }
        };
        window.addEventListener('keydown', onKeyDown);
        return () => window.removeEventListener('keydown', onKeyDown);
    }, [editProfile, isLinkModalOpen, isPronounsModalOpen, pendingCrop, dispatch]);

    const hasChanges = useMemo(() => {
        return (
            displayName !== initialSnapshot.displayName ||
            description !== initialSnapshot.bio ||
            pronouns !== initialSnapshot.pronouns ||
            serializeLinks(profileLinks) !== initialSnapshot.links ||
            !!avatarFile ||
            !!coverFile ||
            removeAvatar ||
            removeCover
        );
    }, [displayName, description, pronouns, profileLinks, avatarFile, coverFile, removeAvatar, removeCover, initialSnapshot]);

    const revokePreviewUrl = (target: CropTarget) => {
        const currentUrl = objectUrlsRef.current[target];
        if (currentUrl?.startsWith('blob:')) {
            URL.revokeObjectURL(currentUrl);
        }
        objectUrlsRef.current[target] = null;
    };

    useEffect(() => {
        if (editProfile) return;
        revokePreviewUrl('cover');
        revokePreviewUrl('avatar');
        setPendingCrop(null);
    }, [editProfile]);

    const handleFileChange = async (event: React.ChangeEvent<HTMLInputElement>, type: CropTarget) => {
        const file = event.target.files?.[0];
        if (file) {
            try {
                const src = await readFileAsDataUrl(file);
                setPendingCrop({
                    target: type,
                    src,
                    fileName: file.name,
                    mimeType: file.type || 'image/jpeg',
                });
            } catch {
                dispatch(showToast({ message: 'Failed to open the selected image.', type: 'error' }));
            }
        }
        event.target.value = '';
    };

    const handleRemoveCover = () => {
        revokePreviewUrl('cover');
        setCoverImage('');
        setCoverFile(null);
        setRemoveCover(true);
    };

    const handleRemoveAvatar = () => {
        revokePreviewUrl('avatar');
        setAvatarImage('');
        setAvatarFile(null);
        setRemoveAvatar(true);
    };

    const handleCropSave = async (file: File, previewUrl: string) => {
        if (!pendingCrop) return;
        revokePreviewUrl(pendingCrop.target);
        objectUrlsRef.current[pendingCrop.target] = previewUrl;
        if (pendingCrop.target === 'cover') {
            setCoverFile(file);
            setCoverImage(previewUrl);
            setRemoveCover(false);
        } else {
            setAvatarFile(file);
            setAvatarImage(previewUrl);
            setRemoveAvatar(false);
        }
        setPendingCrop(null);
    };

    // Pronouns sub-modal handlers
    const openPronounsModal = () => {
        setPronounsDraft(pronouns);
        setIsPronounsModalOpen(true);
    };

    const pronounsDraftCheck = validatePronouns(pronounsDraft);

    const handleCommitPronouns = () => {
        if (!pronounsDraftCheck.valid) return;
        setPronouns(pronounsDraftCheck.value);
        setIsPronounsModalOpen(false);
    };

    // Link sub-modal handlers
    const openAddLinkModal = () => {
        setEditingLinkIndex(null);
        setLinkUrlDraft('');
        setLinkTitleDraft('');
        setShowSupportSites(false);
        setIsLinkModalOpen(true);
    };

    const openEditLinkModal = (index: number) => {
        const target = profileLinks[index];
        if (!target) return;
        setEditingLinkIndex(index);
        setLinkUrlDraft(target.url || '');
        setLinkTitleDraft(target.title || '');
        setShowSupportSites(false);
        setIsLinkModalOpen(true);
    };

    const normalizedLinkDraftUrl = normalizeSafeHttpUrl(linkUrlDraft);
    const canSaveLinkDraft = !!normalizedLinkDraftUrl;

    const handleCommitLink = () => {
        if (!normalizedLinkDraftUrl) return;
        const cleanTitle = linkTitleDraft.trim().slice(0, MAX_PROFILE_LINK_TITLE_LENGTH);
        const existingIcon = editingLinkIndex !== null ? profileLinks[editingLinkIndex]?.iconUrl : undefined;
        const nextLink: ProfileLink = {
            url: normalizedLinkDraftUrl,
            title: cleanTitle || undefined,
            iconUrl: existingIcon,
        };

        if (editingLinkIndex !== null) {
            setProfileLinks((prev) => prev.map((item, idx) => (idx === editingLinkIndex ? nextLink : item)));
        } else if (profileLinks.length < MAX_PROFILE_LINKS) {
            setProfileLinks((prev) => [...prev, nextLink]);
        }
        setIsLinkModalOpen(false);
    };

    const handleDeleteEditingLink = () => {
        if (editingLinkIndex === null) return;
        setProfileLinks((prev) => prev.filter((_, idx) => idx !== editingLinkIndex));
        setIsLinkModalOpen(false);
    };

    // Drag-and-drop link reordering
    const handleLinkDragStart = (index: number) => {
        setDraggedLinkIndex(index);
    };

    const handleLinkDragOver = (e: React.DragEvent, index: number) => {
        e.preventDefault();
        if (draggedLinkIndex !== null && draggedLinkIndex !== index) {
            setDragOverLinkIndex(index);
        }
    };

    const handleLinkDrop = (e: React.DragEvent, targetIndex: number) => {
        e.preventDefault();
        if (draggedLinkIndex !== null && draggedLinkIndex !== targetIndex) {
            setProfileLinks((prev) => {
                const next = [...prev];
                const [moved] = next.splice(draggedLinkIndex, 1);
                next.splice(targetIndex, 0, moved);
                return next;
            });
        }
        setDraggedLinkIndex(null);
        setDragOverLinkIndex(null);
    };

    const handleLinkDragEnd = () => {
        setDraggedLinkIndex(null);
        setDragOverLinkIndex(null);
    };

    const handleSave = async () => {
        if (!hasChanges || isMutationSaving) return;

        const cleanedLinks: ProfileLink[] = [];
        for (const item of profileLinks) {
            const rawUrl = item.url.trim();
            const rawTitle = item.title?.trim() || '';
            if (!rawUrl && !rawTitle) continue;
            const safeUrl = normalizeSafeHttpUrl(rawUrl);
            if (!safeUrl) {
                dispatch(
                    showToast({
                        message: t('profile.invalid_link_url', 'Please enter a valid http:// or https:// URL for each link.'),
                        type: 'error',
                    })
                );
                return;
            }
            cleanedLinks.push({
                url: safeUrl,
                title: rawTitle ? rawTitle.slice(0, MAX_PROFILE_LINK_TITLE_LENGTH) : undefined,
                iconUrl: item.iconUrl,
            });
        }

        const pronounsCheck = validatePronouns(pronouns);
        if (!pronounsCheck.valid) {
            dispatch(
                showToast({
                    message: t('profile.pronouns_too_long', {
                        max: MAX_PRONOUNS_GRAPHEMES,
                        maxBytes: MAX_PRONOUNS_BYTES,
                        defaultValue: `Pronouns must be ${MAX_PRONOUNS_GRAPHEMES} characters or fewer (and under ${MAX_PRONOUNS_BYTES} bytes).`,
                    }),
                    type: 'error',
                })
            );
            return;
        }

        const formData = new FormData();
        formData.append('DisplayName', displayName);
        formData.append('Pronouns', pronounsCheck.value);
        formData.append('Bio', description);
        formData.append('ProfileLinksJson', JSON.stringify(cleanedLinks));

        if (avatarFile) {
            formData.append('Avatar', avatarFile);
        } else if (removeAvatar) {
            formData.append('RemoveAvatar', 'true');
        }

        if (coverFile) {
            formData.append('CoverImage', coverFile);
        } else if (removeCover) {
            formData.append('RemoveCoverImage', 'true');
        }

        try {
            const updatedUser = await updateProfileMutation(formData).unwrap();

            const getFullImageUrl = (url: string | null | undefined): string | undefined => {
                if (!url) return undefined;
                if (url.startsWith('http') || url.startsWith('data:') || url.startsWith('blob:')) {
                    return url;
                }
                const base = API_BASE_URL.replace('/api', '');
                return `${base}${url.startsWith('/') ? '' : '/'}${url}`;
            };

            const fullAvatarUrl = getFullImageUrl(updatedUser.avatarUrl || updatedUser.avatar);
            const fullCoverUrl = getFullImageUrl(updatedUser.coverImage);

            dispatch(updateProfileLocal({
                ...updatedUser,
                avatarUrl: fullAvatarUrl,
                avatar: fullAvatarUrl,
                coverImage: fullCoverUrl,
                pronouns: updatedUser.pronouns ?? (pronounsCheck.value || undefined),
                profileLinks: updatedUser.profileLinks ?? cleanedLinks,
            }));

            if (currentUser) {
                const authorUpdates = {
                    displayName: updatedUser.displayName,
                    pronouns: updatedUser.pronouns ?? (pronounsCheck.value || undefined),
                    avatarUrl: fullAvatarUrl,
                    avatar: fullAvatarUrl,
                    coverImage: fullCoverUrl,
                    bio: updatedUser.bio,
                };

                const identifiers = [
                    currentUser.did,
                    currentUser.handle,
                    currentUser.id,
                    currentUser.username,
                ].filter(Boolean);

                identifiers.forEach((identifier) => {
                    if (identifier) {
                        dispatch(updateAuthorInPosts({ userIdentifier: identifier, updates: authorUpdates }));
                    }
                });
            }

            dispatch(showToast({ message: 'Profile updated.', type: 'success' }));
            dispatch(closeEditProfile());
        } catch (error) {
            console.error('Failed to update profile:', error);
            const errorMessage =
                (error as { data?: { message?: string }; message?: string })?.data?.message ||
                (error as { message?: string })?.message ||
                'Failed to update profile.';
            dispatch(showToast({ message: errorMessage, type: 'error' }));
        }
    };

    if (!editProfile) return null;

    const getFullUrl = (url: string, placeholder: string) => {
        const target = url || placeholder;
        if (!target) return '';
        if (target.startsWith('data:') || target.startsWith('http') || target.startsWith('blob:')) return target;
        const base = API_BASE_URL.replace('/api', '');
        return `${base}${target.startsWith('/') ? '' : '/'}${target}`;
    };

    return createPortal(
        <>
            {/* Main Edit Profile Dialog */}
            <div
                className="fixed inset-0 z-50 flex flex-col items-center overflow-y-auto px-5 py-[10vh]"
                onClick={() => dispatch(closeEditProfile())}
            >
                {/* Backdrop */}
                <div className="fixed inset-0 bg-black/80 animate-in fade-in duration-150" aria-hidden="true" />

                <input
                    type="file"
                    ref={coverInputRef}
                    className="absolute w-0 h-0 opacity-0 pointer-events-none"
                    accept="image/*"
                    onChange={(e: React.ChangeEvent<HTMLInputElement>) => handleFileChange(e, 'cover')}
                />
                <input
                    type="file"
                    ref={avatarInputRef}
                    className="absolute w-0 h-0 opacity-0 pointer-events-none"
                    accept="image/*"
                    onChange={(e: React.ChangeEvent<HTMLInputElement>) => handleFileChange(e, 'avatar')}
                />

                <div
                    role="dialog"
                    aria-modal="true"
                    aria-label={t('profile.edit_profile_title', 'Edit profile')}
                    tabIndex={-1}
                    onClick={(e) => e.stopPropagation()}
                    className="relative z-20 w-full max-w-[600px] rounded-[20px] border border-[#c0cad8] dark:border-dark-border bg-white dark:bg-dark-bg shadow-[0_0_30px_rgba(0,0,0,0.1)] overflow-hidden animate-in fade-in zoom-in-95 duration-200"
                >
                    {/* Header */}
                    <div className="relative flex flex-row items-center justify-center w-full min-h-[50px] py-2 border-b border-[#c0cad8] dark:border-dark-border bg-white dark:bg-dark-bg">
                        <button
                            type="button"
                            data-testid="editProfileCancelBtn"
                            onClick={() => dispatch(closeEditProfile())}
                            className="absolute left-[6px] px-[14px] py-2 rounded-full text-[15px] leading-[20px] tracking-[0.25px] font-medium text-[#0059d6] dark:text-primary-400 hover:bg-[#eff2f6] dark:hover:bg-dark-surface transition-colors cursor-pointer"
                        >
                            {t('common.cancel', 'Cancel')}
                        </button>
                        <h2 className="text-[16.9px] leading-[22px] tracking-[0.25px] font-semibold text-black dark:text-dark-text text-center">
                            {t('profile.edit_profile_title', 'Edit profile')}
                        </h2>
                        <button
                            type="button"
                            data-testid="editProfileSaveBtn"
                            onClick={() => {
                                void handleSave();
                            }}
                            disabled={!hasChanges || isMutationSaving}
                            aria-disabled={!hasChanges || isMutationSaving}
                            className={`absolute right-[6px] px-[14px] py-2 rounded-full text-[15px] leading-[20px] tracking-[0.25px] font-medium transition-colors ${
                                !hasChanges || isMutationSaving
                                    ? 'text-[#8798b0] opacity-50 cursor-default'
                                    : 'text-[#006aff] dark:text-primary-400 hover:bg-[#e5f0ff] dark:hover:bg-primary-900/20 cursor-pointer'
                            }`}
                        >
                            {t('settings.save', 'Save')}
                        </button>
                    </div>

                    {/* Body */}
                    <div className="pb-6">
                        {/* Banner + Avatar */}
                        <div className="relative">
                            <Dropdown
                                className="block w-full"
                                trigger={
                                    <button
                                        type="button"
                                        data-testid="changeBannerBtn"
                                        aria-label={t('profile.change_cover', 'Edit banner')}
                                        className="relative block w-full h-[150px] overflow-hidden bg-gray-200 dark:bg-dark-surface cursor-pointer group"
                                    >
                                        <img
                                            src={getFullUrl(coverImage, COVER_PLACEHOLDER)}
                                            alt="Banner"
                                            className="w-full h-full object-cover"
                                        />
                                        <span className="absolute bottom-[10px] right-[10px] w-[28px] h-[28px] rounded-full bg-[#f9fafb] dark:bg-dark-surface border border-[#dce2ea] dark:border-dark-border flex items-center justify-center text-black dark:text-dark-text shadow-sm group-hover:bg-[#eff2f6] dark:group-hover:bg-dark-hover transition-colors">
                                            <CameraIcon />
                                        </span>
                                    </button>
                                }
                                items={[
                                    { id: 'upload_cover', label: t('profile.upload_from_files', 'Upload from Files'), icon: <FiCamera size={16} />, onClick: () => coverInputRef.current?.click(), hasDivider: true },
                                    { id: 'remove_cover', label: t('profile.remove_cover', 'Remove cover'), icon: <FiX size={16} />, onClick: handleRemoveCover, danger: true },
                                ]}
                                align="right"
                            />

                            <div className="absolute top-[80px] left-[20px] w-[84px] h-[84px] rounded-full border-2 border-white dark:border-dark-bg bg-white dark:bg-dark-bg">
                                <Dropdown
                                    className="block w-full h-full"
                                    trigger={
                                        <button
                                            type="button"
                                            data-testid="changeAvatarBtn"
                                            aria-label={t('profile.change_avatar', 'Edit avatar')}
                                            className="relative block w-[80px] h-[80px] rounded-full cursor-pointer group"
                                        >
                                            <img
                                                src={getFullUrl(avatarImage, AVATAR_PLACEHOLDER)}
                                                alt="Avatar"
                                                className="w-[80px] h-[80px] rounded-full object-cover bg-gray-100 dark:bg-dark-surface"
                                            />
                                            <span className="absolute bottom-0 right-0 w-[28px] h-[28px] rounded-full bg-[#f9fafb] dark:bg-dark-surface border border-[#dce2ea] dark:border-dark-border flex items-center justify-center text-black dark:text-dark-text shadow-sm group-hover:bg-[#eff2f6] dark:group-hover:bg-dark-hover transition-colors">
                                                <CameraIcon />
                                            </span>
                                        </button>
                                    }
                                    items={[
                                        { id: 'upload_avatar', label: t('profile.upload_from_files', 'Upload from Files'), icon: <FiCamera size={16} />, onClick: () => avatarInputRef.current?.click(), hasDivider: true },
                                        { id: 'remove_avatar', label: t('profile.remove_photo', 'Remove photo'), icon: <FiX size={16} />, onClick: handleRemoveAvatar, danger: true },
                                    ]}
                                    align="left"
                                />
                            </div>
                        </div>

                        {/* Fields */}
                        <div className="mt-[32px] px-[20px] flex flex-col gap-[20px]">
                            {/* Name */}
                            <div>
                                <label className="block text-[13.1px] leading-[17px] tracking-[0.25px] font-medium text-[#405168] dark:text-dark-text-secondary mb-[8px]">
                                    {t('profile.display_name', 'Name')}
                                </label>
                                <input
                                    type="text"
                                    data-testid="editProfileDisplayNameInput"
                                    aria-label={t('profile.display_name', 'Name')}
                                    value={displayName}
                                    onChange={(e: React.ChangeEvent<HTMLInputElement>) => setDisplayName(e.target.value)}
                                    placeholder={t('profile.display_name_placeholder', 'e.g. Alice Lastname')}
                                    className="w-full px-4 py-[11px] bg-[#eff2f6] dark:bg-dark-surface rounded-[10px] border border-transparent focus:border-[#006aff] outline-none text-[15px] leading-[18px] tracking-[0.25px] text-black dark:text-dark-text placeholder:text-[#667b99] transition-colors"
                                />
                            </div>

                            {/* Bio */}
                            <div>
                                <label className="block text-[13.1px] leading-[17px] tracking-[0.25px] font-medium text-[#405168] dark:text-dark-text-secondary mb-[8px]">
                                    {t('profile.description', 'Bio')}
                                </label>
                                <textarea
                                    data-testid="editProfileDescriptionInput"
                                    aria-label={t('profile.description', 'Bio')}
                                    value={description}
                                    onChange={(e: React.ChangeEvent<HTMLTextAreaElement>) => setDescription(e.target.value)}
                                    placeholder={t('profile.bio_placeholder', 'Tell us a bit about yourself')}
                                    className="w-full px-4 py-[11px] bg-[#eff2f6] dark:bg-dark-surface rounded-[10px] border border-transparent focus:border-[#006aff] outline-none text-[15px] leading-[18px] tracking-[0.25px] text-black dark:text-dark-text placeholder:text-[#667b99] min-h-[80px] resize-y transition-colors"
                                />
                            </div>

                            {/* Pronouns */}
                            <div>
                                <label className="block text-[13.1px] leading-[17px] tracking-[0.25px] font-medium text-[#405168] dark:text-dark-text-secondary mb-[8px]">
                                    {t('profile.pronouns', 'Pronouns')}
                                </label>
                                <div className="flex flex-wrap items-center gap-2">
                                    {pronouns.trim() ? (
                                        <button
                                            type="button"
                                            data-testid="editProfilePronounsBtn"
                                            aria-label={t('profile.edit_pronouns', 'Edit pronouns')}
                                            onClick={openPronounsModal}
                                            className="inline-flex items-center justify-center bg-[#eff2f6] dark:bg-dark-surface hover:bg-[#e4e7eb] dark:hover:bg-dark-hover text-black dark:text-dark-text rounded-full px-3 py-[6px] text-[13.1px] leading-[17px] tracking-[0.25px] font-medium transition-colors cursor-pointer"
                                        >
                                            {pronouns.trim()}
                                        </button>
                                    ) : (
                                        <button
                                            type="button"
                                            data-testid="editProfilePronounsBtn"
                                            aria-label={t('profile.add_pronouns', 'Add pronouns')}
                                            onClick={openPronounsModal}
                                            className="inline-flex items-center justify-center gap-[5px] bg-white dark:bg-dark-bg hover:bg-[#f9fafb] dark:hover:bg-dark-surface rounded-full border border-dashed border-[#526580] dark:border-dark-border pl-[9px] pr-[11px] py-[5px] text-[13.1px] leading-[17px] tracking-[0.25px] font-medium text-[#526580] dark:text-dark-text-secondary transition-colors cursor-pointer"
                                        >
                                            <span className="inline-flex items-center justify-center w-[17px] h-[17px] -mx-[2px]">
                                                <PlusIcon />
                                            </span>
                                            <span className="-ml-[2px]">{t('profile.add_pronouns', 'Add pronouns')}</span>
                                        </button>
                                    )}
                                </div>
                            </div>

                            {/* Links */}
                            <div>
                                <label className="block text-[13.1px] leading-[17px] tracking-[0.25px] font-medium text-[#405168] dark:text-dark-text-secondary mb-[8px]">
                                    {t('profile.links_title', 'Links')}
                                </label>
                                <div className="flex flex-wrap items-center gap-[8px]">
                                    {profileLinks.map((link, index) => {
                                        const label = getProfileLinkLabel(link);
                                        const supportPlatform = getCreatorSupportPlatform(link.url);
                                        const isDragging = draggedLinkIndex === index;
                                        const isDragOver = dragOverLinkIndex === index;

                                        return (
                                            <button
                                                key={`${link.url}-${index}`}
                                                type="button"
                                                draggable
                                                onDragStart={() => handleLinkDragStart(index)}
                                                onDragOver={(e) => handleLinkDragOver(e, index)}
                                                onDrop={(e) => handleLinkDrop(e, index)}
                                                onDragEnd={handleLinkDragEnd}
                                                onClick={() => openEditLinkModal(index)}
                                                data-testid="profileLinkEditorPill"
                                                aria-label={`Edit ${label}`}
                                                className={`inline-flex items-center justify-center gap-[5px] rounded-full pl-[10px] pr-[8px] py-[6px] text-[13.1px] leading-[17px] tracking-[0.25px] font-medium max-w-full transition-all cursor-grab active:cursor-grabbing ${
                                                    supportPlatform
                                                        ? 'bg-[#16a34a] hover:bg-[#15803d] text-white'
                                                        : 'bg-[#eff2f6] dark:bg-dark-surface hover:bg-[#e4e7eb] dark:hover:bg-dark-hover text-black dark:text-dark-text'
                                                } ${isDragging ? 'opacity-50 scale-95' : ''} ${
                                                    isDragOver ? 'ring-2 ring-[#006aff]' : ''
                                                }`}
                                            >
                                                <span className="inline-flex items-center justify-center w-[17px] h-[17px] -mx-[2px] flex-shrink-0">
                                                    {supportPlatform ? (
                                                        <FiHeart size={15} className="text-white" />
                                                    ) : link.iconUrl ? (
                                                        <img src={link.iconUrl} alt="" className="w-4 h-4 rounded-sm object-cover" />
                                                    ) : (
                                                        <GlobeIcon className="text-[#405168] dark:text-dark-text-secondary" />
                                                    )}
                                                </span>
                                                <span className="truncate min-w-0 max-w-[260px]">{label}</span>
                                                <GripDotsIcon
                                                    className={`-ml-[2px] flex-shrink-0 ${
                                                        supportPlatform ? 'text-white/80' : 'text-[#8798b0]'
                                                    }`}
                                                />
                                            </button>
                                        );
                                    })}

                                    {profileLinks.length < MAX_PROFILE_LINKS && (
                                        <button
                                            type="button"
                                            data-testid="profileLinkAddBtn"
                                            aria-label={t('profile.add_link', 'Add a link')}
                                            onClick={openAddLinkModal}
                                            className="inline-flex items-center justify-center gap-[5px] bg-white dark:bg-dark-bg hover:bg-[#f9fafb] dark:hover:bg-dark-surface rounded-full border border-dashed border-[#526580] dark:border-dark-border pl-[9px] pr-[11px] py-[5px] text-[13.1px] leading-[17px] tracking-[0.25px] font-medium text-[#526580] dark:text-dark-text-secondary transition-colors cursor-pointer"
                                        >
                                            <span className="inline-flex items-center justify-center w-[17px] h-[17px] -mx-[2px]">
                                                <PlusIcon />
                                            </span>
                                            <span className="-ml-[2px]">{t('profile.add_link', 'Add link')}</span>
                                        </button>
                                    )}
                                </div>
                            </div>
                        </div>
                    </div>
                </div>
            </div>

            {/* Add / Edit Pronouns Sub-Modal */}
            {isPronounsModalOpen && (
                <div
                    className="fixed inset-0 z-[60] flex items-center justify-center p-5 bg-black/50 animate-in fade-in duration-150"
                    onClick={() => setIsPronounsModalOpen(false)}
                >
                    <div
                        role="dialog"
                        aria-modal="true"
                        aria-label={pronouns.trim() ? t('profile.edit_pronouns', 'Edit pronouns') : t('profile.add_pronouns', 'Add pronouns')}
                        tabIndex={-1}
                        onClick={(e) => e.stopPropagation()}
                        className="relative w-full max-w-[480px] rounded-[20px] border border-[#c0cad8] dark:border-dark-border bg-white dark:bg-dark-bg p-6 shadow-[0_0_30px_rgba(0,0,0,0.1)] animate-in fade-in zoom-in-95 duration-200"
                    >
                        <button
                            type="button"
                            aria-label="Close"
                            onClick={() => setIsPronounsModalOpen(false)}
                            className="absolute top-5 right-5 w-[33px] h-[33px] rounded-full bg-[#eff2f6] dark:bg-dark-surface hover:bg-[#e4e7eb] dark:hover:bg-dark-hover text-[#405168] dark:text-dark-text flex items-center justify-center transition-colors cursor-pointer"
                        >
                            <CloseIcon />
                        </button>

                        <div className="flex flex-col gap-6 mt-2">
                            <div className="flex flex-col gap-2">
                                <h3 className="text-[20.6px] leading-[24px] tracking-[0.25px] font-bold text-black dark:text-dark-text pr-12">
                                    {pronouns.trim() ? t('profile.edit_pronouns', 'Edit pronouns') : t('profile.add_pronouns', 'Add pronouns')}
                                </h3>
                                <p className="text-[15px] leading-[20px] tracking-[0.25px] text-[#232e3e] dark:text-dark-text-secondary">
                                    {t('profile.pronouns_subtitle', 'Your pronouns show next to your handle on your profile.')}
                                </p>
                            </div>

                            <div className="flex flex-col gap-3">
                                <div role="group" aria-label={t('profile.pronouns', 'Pronouns')} className="flex flex-wrap gap-2">
                                    {PRONOUN_PRESETS.map((preset, idx) => {
                                        const active = isPronounPresetActive(pronounsDraft, preset);
                                        return (
                                            <button
                                                key={preset}
                                                type="button"
                                                role="checkbox"
                                                aria-checked={active}
                                                data-testid={`profilePronouns-${idx}`}
                                                onClick={() => setPronounsDraft((prev) => togglePronounPreset(prev, preset))}
                                                className={`rounded-full px-[14px] py-[8px] text-[13.1px] leading-[17px] tracking-[0.25px] font-medium transition-colors cursor-pointer ${
                                                    active
                                                        ? 'bg-[#006aff] text-white hover:bg-[#0059d6]'
                                                        : 'bg-[#eff2f6] dark:bg-dark-surface hover:bg-[#e4e7eb] dark:hover:bg-dark-hover text-black dark:text-dark-text'
                                                }`}
                                            >
                                                {preset}
                                            </button>
                                        );
                                    })}
                                </div>

                                <div>
                                    <input
                                        type="text"
                                        autoFocus
                                        data-testid="editProfilePronounsInput"
                                        aria-label={t('profile.pronouns', 'Pronouns')}
                                        value={pronounsDraft}
                                        onChange={(e: React.ChangeEvent<HTMLInputElement>) => setPronounsDraft(e.target.value)}
                                        onKeyDown={(e) => {
                                            if (e.key === 'Enter' && pronounsDraftCheck.valid) {
                                                e.preventDefault();
                                                handleCommitPronouns();
                                            }
                                        }}
                                        placeholder={t('profile.pronouns_placeholder', 'e.g. they/them')}
                                        autoCapitalize="none"
                                        autoCorrect="off"
                                        spellCheck={false}
                                        className={`w-full px-4 py-[11px] bg-[#eff2f6] dark:bg-dark-surface rounded-[10px] border outline-none text-[15px] leading-[18px] tracking-[0.25px] text-black dark:text-dark-text placeholder:text-[#667b99] transition-colors ${
                                            !pronounsDraftCheck.valid
                                                ? 'border-red-400 focus:border-red-500'
                                                : 'border-transparent focus:border-[#006aff]'
                                        }`}
                                    />
                                    {!pronounsDraftCheck.valid && (
                                        <p className="text-[12px] text-red-500 mt-1.5">
                                            {t('profile.pronouns_too_long', {
                                                max: MAX_PRONOUNS_GRAPHEMES,
                                                maxBytes: MAX_PRONOUNS_BYTES,
                                                defaultValue: `Pronouns must be ${MAX_PRONOUNS_GRAPHEMES} characters or fewer (and under ${MAX_PRONOUNS_BYTES} bytes).`,
                                            })}
                                        </p>
                                    )}
                                </div>
                            </div>

                            <button
                                type="button"
                                data-testid="editProfilePronounsDoneBtn"
                                onClick={handleCommitPronouns}
                                disabled={!pronounsDraftCheck.valid}
                                className="w-full flex items-center justify-center rounded-full bg-[#006aff] hover:bg-[#0059d6] text-white py-3 px-6 text-[15px] leading-[20px] tracking-[0.25px] font-medium transition-colors disabled:opacity-50 disabled:cursor-default cursor-pointer"
                            >
                                {t('common.done', 'Done')}
                            </button>
                        </div>
                    </div>
                </div>
            )}

            {/* Add / Edit Link Sub-Modal */}
            {isLinkModalOpen && (
                <div
                    className="fixed inset-0 z-[60] flex items-center justify-center p-5 bg-black/50 animate-in fade-in duration-150"
                    onClick={() => setIsLinkModalOpen(false)}
                >
                    <div
                        role="dialog"
                        aria-modal="true"
                        aria-label={editingLinkIndex !== null ? t('profile.edit_link', 'Edit link') : t('profile.add_a_link', 'Add a link')}
                        tabIndex={-1}
                        onClick={(e) => e.stopPropagation()}
                        className="relative w-full max-w-[480px] rounded-[20px] border border-[#c0cad8] dark:border-dark-border bg-white dark:bg-dark-bg p-6 shadow-[0_0_30px_rgba(0,0,0,0.1)] animate-in fade-in zoom-in-95 duration-200"
                    >
                        <button
                            type="button"
                            aria-label="Cancel"
                            onClick={() => setIsLinkModalOpen(false)}
                            className="absolute top-5 right-5 w-[33px] h-[33px] rounded-full bg-[#eff2f6] dark:bg-dark-surface hover:bg-[#e4e7eb] dark:hover:bg-dark-hover text-[#405168] dark:text-dark-text flex items-center justify-center transition-colors cursor-pointer"
                        >
                            <CloseIcon />
                        </button>

                        <div className="flex flex-col gap-6 mt-2">
                            <div className="flex flex-col gap-2">
                                <h3 className="text-[20.6px] leading-[24px] tracking-[0.25px] font-bold text-black dark:text-dark-text pr-12">
                                    {editingLinkIndex !== null ? t('profile.edit_link', 'Edit link') : t('profile.add_a_link', 'Add a link')}
                                </h3>
                                <p className="text-[15px] leading-[20px] tracking-[0.25px] text-[#232e3e] dark:text-dark-text-secondary">
                                    {t(
                                        'profile.links_modal_subtitle',
                                        'Links show as buttons under your bio. Links to support sites like Ko-fi or Patreon show as a green button.'
                                    )}{' '}
                                    <button
                                        type="button"
                                        onClick={() => setShowSupportSites((v) => !v)}
                                        className="text-[#006aff] hover:underline cursor-pointer inline"
                                    >
                                        {t('profile.view_all_support_sites', 'View all support sites')}
                                    </button>
                                </p>
                                {showSupportSites && (
                                    <div className="text-[13.1px] text-[#405168] dark:text-dark-text-secondary bg-[#eff2f6] dark:bg-dark-surface rounded-[10px] px-3 py-2">
                                        Supported green buttons: <span className="font-medium text-black dark:text-dark-text">Ko-fi</span> (`ko-fi.com`), <span className="font-medium text-black dark:text-dark-text">Patreon</span> (`patreon.com`).
                                    </div>
                                )}
                            </div>

                            <div className="flex flex-col gap-4">
                                <div>
                                    <label className="block text-[13.1px] leading-[17px] tracking-[0.25px] font-medium text-[#405168] dark:text-dark-text-secondary mb-[8px]">
                                        {t('profile.link_url', 'Link')}
                                    </label>
                                    <div className="flex items-center gap-2 w-full px-3 bg-[#eff2f6] dark:bg-dark-surface rounded-[10px] border border-transparent focus-within:border-[#006aff] transition-colors">
                                        <LinkIcon className="text-[#667b99]" />
                                        <input
                                            type="url"
                                            autoFocus
                                            data-testid="profileLinkUrlInput"
                                            aria-label={t('profile.link_url', 'Link')}
                                            value={linkUrlDraft}
                                            onChange={(e: React.ChangeEvent<HTMLInputElement>) => setLinkUrlDraft(e.target.value)}
                                            onKeyDown={(e) => {
                                                if (e.key === 'Enter' && canSaveLinkDraft) {
                                                    e.preventDefault();
                                                    handleCommitLink();
                                                }
                                            }}
                                            placeholder={t('profile.link_url_placeholder', 'yoursite.com')}
                                            autoCapitalize="none"
                                            autoCorrect="off"
                                            spellCheck={false}
                                            className="flex-1 min-w-0 py-[11px] px-1 bg-transparent outline-none text-[15px] leading-[18px] tracking-[0.25px] text-black dark:text-dark-text placeholder:text-[#667b99]"
                                        />
                                    </div>
                                </div>

                                <div>
                                    <label className="block text-[13.1px] leading-[17px] tracking-[0.25px] font-medium text-[#405168] dark:text-dark-text-secondary mb-[8px]">
                                        {t('profile.link_title', 'Title (optional)')}
                                    </label>
                                    <input
                                        type="text"
                                        maxLength={MAX_PROFILE_LINK_TITLE_LENGTH}
                                        data-testid="profileLinkTitleInput"
                                        aria-label={t('profile.link_title', 'Title')}
                                        value={linkTitleDraft}
                                        onChange={(e: React.ChangeEvent<HTMLInputElement>) => setLinkTitleDraft(e.target.value)}
                                        onKeyDown={(e) => {
                                            if (e.key === 'Enter' && canSaveLinkDraft) {
                                                e.preventDefault();
                                                handleCommitLink();
                                            }
                                        }}
                                        placeholder={t('profile.link_title_placeholder', 'e.g. Portfolio')}
                                        className="w-full px-4 py-[11px] bg-[#eff2f6] dark:bg-dark-surface rounded-[10px] border border-transparent focus:border-[#006aff] outline-none text-[15px] leading-[18px] tracking-[0.25px] text-black dark:text-dark-text placeholder:text-[#667b99] transition-colors"
                                    />
                                </div>
                            </div>

                            <div className="flex flex-col gap-2">
                                <button
                                    type="button"
                                    data-testid="profileLinkSaveBtn"
                                    onClick={handleCommitLink}
                                    disabled={!canSaveLinkDraft}
                                    aria-disabled={!canSaveLinkDraft}
                                    className={`w-full flex items-center justify-center rounded-full py-3 px-6 text-[15px] leading-[20px] tracking-[0.25px] font-medium text-white transition-colors ${
                                        canSaveLinkDraft
                                            ? 'bg-[#006aff] hover:bg-[#0059d6] cursor-pointer'
                                            : 'bg-[#a8ccff] opacity-50 cursor-default'
                                    }`}
                                >
                                    {editingLinkIndex !== null ? t('settings.save', 'Save') : t('profile.add_link', 'Add link')}
                                </button>

                                {editingLinkIndex !== null && (
                                    <button
                                        type="button"
                                        onClick={handleDeleteEditingLink}
                                        className="w-full flex items-center justify-center rounded-full py-2.5 px-6 text-[15px] leading-[20px] tracking-[0.25px] font-medium text-red-500 hover:bg-red-50 dark:hover:bg-red-900/20 transition-colors cursor-pointer"
                                    >
                                        {t('profile.remove_link', 'Remove link')}
                                    </button>
                                )}
                            </div>
                        </div>
                    </div>
                </div>
            )}

            <ImageEditorModal
                isOpen={!!pendingCrop}
                imageSrc={pendingCrop?.src || ''}
                title="Edit image"
                aspect={pendingCrop?.target === 'avatar' ? 1 : 3}
                cropShape={pendingCrop?.target === 'avatar' ? 'round' : 'rect'}
                fileName={pendingCrop?.fileName || 'profile-image.jpg'}
                mimeType={pendingCrop?.mimeType || 'image/jpeg'}
                outputWidth={pendingCrop?.target === 'avatar' ? 1000 : 1500}
                outputHeight={pendingCrop?.target === 'avatar' ? 1000 : 500}
                onCancel={() => setPendingCrop(null)}
                onSave={handleCropSave}
            />
        </>,
        document.body
    );
};

export default EditProfileModal;
