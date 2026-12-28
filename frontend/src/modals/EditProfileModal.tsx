import React, { useState, useEffect, useRef } from 'react';
import { createPortal } from 'react-dom';
import { FiX, FiCamera, FiLink, FiPlus, FiTrash2, FiChevronUp, FiChevronDown } from 'react-icons/fi';
import { useAppSelector } from '../hooks/useAppSelector';
import { useAppDispatch } from '../hooks/useAppDispatch';
import { closeEditProfile } from '../redux/slices/modalsSlice';
import { useUpdateProfileMutation } from '../redux/api/authApi';
import { updateUser } from '../redux/slices/authSlice';
import { updateProfileLocal, fetchUserProfile } from '../redux/slices/userSlice';
import { updateAuthorInPosts } from '../redux/slices/postsSlice';
import { showToast } from '../redux/slices/toastSlice';
import { useTranslation } from 'react-i18next';
import Dropdown from '../components/common/Dropdown';
import ImageEditorModal from '../components/common/ImageEditorModal';
import { API_BASE_URL, AVATAR_PLACEHOLDER, COVER_PLACEHOLDER } from '../constants';
import { RootState } from '../redux/store';
import { readFileAsDataUrl } from '../utils/imageCrop';
import { AccountManager } from '../utils/accountManager';
import { ProfileLink } from '../types';
import { MAX_PROFILE_LINKS, MAX_PROFILE_LINK_TITLE_LENGTH, normalizeSafeHttpUrl } from '../utils/profileLinks';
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
    const objectUrlsRef = useRef<{ cover: string | null; avatar: string | null }>({ cover: null, avatar: null });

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

    const coverInputRef = useRef<HTMLInputElement>(null);
    const avatarInputRef = useRef<HTMLInputElement>(null);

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
            } catch (error) {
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

    const revokePreviewUrl = (target: CropTarget) => {
        const currentUrl = objectUrlsRef.current[target];
        if (currentUrl?.startsWith('blob:')) {
            URL.revokeObjectURL(currentUrl);
        }
        objectUrlsRef.current[target] = null;
    };

    const handleCropSave = async (file: File, previewUrl: string) => {
        if (!pendingCrop) {
            return;
        }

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

    useEffect(() => {
        if (editProfile) {
            return;
        }

        revokePreviewUrl('cover');
        revokePreviewUrl('avatar');
        setPendingCrop(null);
    }, [editProfile]);

    const handleAddLink = () => {
        if (profileLinks.length >= MAX_PROFILE_LINKS) return;
        setProfileLinks((prev) => [...prev, { url: '', title: '' }]);
    };

    const handleUpdateLink = (index: number, field: 'url' | 'title', value: string) => {
        setProfileLinks((prev) =>
            prev.map((item, i) => (i === index ? { ...item, [field]: value } : item))
        );
    };

    const handleRemoveLink = (index: number) => {
        setProfileLinks((prev) => prev.filter((_, i) => i !== index));
    };

    const handleMoveLink = (index: number, direction: -1 | 1) => {
        const targetIndex = index + direction;
        if (targetIndex < 0 || targetIndex >= profileLinks.length) return;
        setProfileLinks((prev) => {
            const next = [...prev];
            const [moved] = next.splice(index, 1);
            next.splice(targetIndex, 0, moved);
            return next;
        });
    };

    const handleSave = async () => {
        const cleanedLinks: ProfileLink[] = [];
        for (const item of profileLinks) {
            const rawUrl = item.url.trim();
            const rawTitle = item.title?.trim() || '';
            // Skip completely blank placeholder rows
            if (!rawUrl && !rawTitle) {
                continue;
            }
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
            
            console.log('Updated user from backend:', updatedUser);
            
            // Helper function to ensure full URL for images
            const getFullImageUrl = (url: string | null | undefined): string | undefined => {
                if (!url) return undefined;
                if (url.startsWith('http') || url.startsWith('data:') || url.startsWith('blob:')) {
                    return url;
                }
                // Relative URL - prepend base URL
                const base = API_BASE_URL.replace('/api', '');
                return `${base}${url.startsWith('/') ? '' : '/'}${url}`;
            };
            
            const fullAvatarUrl = getFullImageUrl(updatedUser.avatarUrl || updatedUser.avatar);
            const fullCoverUrl = getFullImageUrl(updatedUser.coverImage);
            
            // Update the profile in userSlice (for profile page)
            // Note: authSlice.user is updated automatically by RTK matcher
            dispatch(updateProfileLocal({
                ...updatedUser,
                avatarUrl: fullAvatarUrl,
                avatar: fullAvatarUrl,
                coverImage: fullCoverUrl,
                pronouns: updatedUser.pronouns ?? (pronounsCheck.value || undefined),
                profileLinks: updatedUser.profileLinks ?? cleanedLinks,
            }));
            
            console.log('Profile updated locally in userSlice');
            
            // Update author info in all posts by this user
            if (currentUser) {
                const authorUpdates = {
                    displayName: updatedUser.displayName,
                    pronouns: updatedUser.pronouns ?? (pronounsCheck.value || undefined),
                    avatarUrl: fullAvatarUrl,
                    avatar: fullAvatarUrl,
                    coverImage: fullCoverUrl,
                    bio: updatedUser.bio,
                };
                
                console.log('Dispatching author updates:', authorUpdates);
                
                // Try all possible identifiers to maximize match chance
                const identifiers = [
                    currentUser.did,
                    currentUser.handle,
                    currentUser.id,
                    currentUser.username
                ].filter(Boolean);
                
                // Dispatch update for each identifier
                identifiers.forEach(identifier => {
                    if (identifier) {
                        console.log('Updating posts for identifier:', identifier);
                        dispatch(updateAuthorInPosts({
                            userIdentifier: identifier,
                            updates: authorUpdates
                        }));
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
        <div className="fixed inset-0 z-50 flex items-end lg:items-center justify-center lg:p-4 bg-black/70 backdrop-blur-sm">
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

            <div className="bg-white dark:bg-dark-bg w-full lg:max-w-[600px] rounded-t-2xl lg:rounded-2xl overflow-hidden flex flex-col max-h-[90vh] shadow-2xl animate-in fade-in slide-in-from-bottom-2 lg:zoom-in duration-200">
                <div className="flex items-center justify-between px-4 py-3 border-b border-gray-100 dark:border-dark-border">
                    <button
                        onClick={() => dispatch(closeEditProfile())}
                        className="text-gray-900 dark:text-dark-text font-bold hover:opacity-70 transition-opacity px-2 py-1"
                    >
                        {t('common.cancel')}
                    </button>
                    <h2 className="text-[17px] font-black text-gray-900 dark:text-dark-text">
                        {t('profile.edit_profile_title')}
                    </h2>
                    <button
                        onClick={() => {
                            void handleSave();
                        }}
                        disabled={isMutationSaving}
                        className="bg-primary-500 text-white rounded-full px-4 py-1.5 font-bold hover:bg-primary-600 transition-colors disabled:opacity-60"
                    >
                        {t('settings.save')}
                    </button>
                </div>

                <div className="overflow-y-auto flex-1 pb-10">
                    <div className="relative h-36 sm:h-44 bg-gray-200 dark:bg-dark-surface group">
                        <img
                            src={getFullUrl(coverImage, COVER_PLACEHOLDER)}
                            alt="Cover"
                            className="w-full h-full object-cover transition-opacity"
                        />
                        <div className="absolute inset-0 flex items-center justify-center bg-black/30">
                            <Dropdown
                                trigger={
                                    <div className="bg-black/40 p-3 rounded-full text-white backdrop-blur-sm cursor-pointer hover:bg-black/50 transition-colors">
                                        <FiCamera size={24} />
                                    </div>
                                }
                                items={[
                                    { id: 'upload_cover', label: t('profile.upload_from_files'), icon: <FiCamera size={18} />, onClick: () => coverInputRef.current?.click(), hasDivider: true },
                                    { id: 'remove_cover', label: t('profile.remove_cover'), icon: <FiX size={18} />, onClick: handleRemoveCover, danger: true },
                                ]}
                                align="center"
                                className="z-50"
                            />
                        </div>
                    </div>

                    <div className="px-5 relative mb-2">
                        <div className="absolute -top-14 sm:-top-16 left-4 rounded-full w-[100px] h-[100px] bg-white dark:bg-dark-bg p-[3px]">
                            <div className="w-full h-full relative bg-gray-100 dark:bg-dark-surface rounded-full overflow-hidden group">
                                <img
                                    src={getFullUrl(avatarImage, AVATAR_PLACEHOLDER)}
                                    alt="Avatar"
                                    className="w-full h-full object-cover"
                                />
                                <div className="absolute inset-0 flex items-center justify-center bg-black/30">
                                    <Dropdown
                                        trigger={
                                            <div className="bg-black/40 p-2 rounded-full text-white backdrop-blur-sm cursor-pointer hover:bg-black/50 transition-colors">
                                                <FiCamera size={20} />
                                            </div>
                                        }
                                        items={[
                                            { id: 'upload_avatar', label: t('profile.upload_from_files'), icon: <FiCamera size={18} />, onClick: () => avatarInputRef.current?.click(), hasDivider: true },
                                            { id: 'remove_avatar', label: t('profile.remove_photo'), icon: <FiX size={18} />, onClick: handleRemoveAvatar, danger: true },
                                        ]}
                                        align="left"
                                        className="z-50"
                                    />
                                </div>
                            </div>
                        </div>
                    </div>

                    <div className="px-5 pt-12 sm:pt-14 space-y-6">
                        <div>
                            <label className="block text-[13px] font-bold text-gray-500 dark:text-dark-text-secondary mb-[6px]">
                                {t('profile.display_name')}
                            </label>
                            <input
                                type="text"
                                value={displayName}
                                onChange={(e: React.ChangeEvent<HTMLInputElement>) => setDisplayName(e.target.value)}
                                className="w-full px-3 py-2.5 bg-gray-50 dark:bg-dark-surface rounded-lg border border-gray-200 dark:border-dark-border focus:border-primary-500 focus:ring-1 focus:ring-primary-500 outline-none text-gray-900 dark:text-dark-text text-[15px] transition-all"
                                placeholder={t('profile.display_name')}
                            />
                        </div>

                        {(() => {
                            const pCheck = validatePronouns(pronouns);
                            return (
                                <div>
                                    <div className="flex items-center justify-between mb-[6px]">
                                        <label className="block text-[13px] font-bold text-gray-500 dark:text-dark-text-secondary">
                                            {t('profile.pronouns', 'Pronouns')}
                                        </label>
                                        <span
                                            className={`text-[12px] ${
                                                !pCheck.valid
                                                    ? 'text-red-500 font-semibold'
                                                    : 'text-gray-400 dark:text-dark-text-secondary'
                                            }`}
                                        >
                                            {pCheck.graphemes} / {MAX_PRONOUNS_GRAPHEMES}
                                        </span>
                                    </div>
                                    <input
                                        type="text"
                                        value={pronouns}
                                        onChange={(e: React.ChangeEvent<HTMLInputElement>) => setPronouns(e.target.value)}
                                        className={`w-full px-3 py-2.5 bg-gray-50 dark:bg-dark-surface rounded-lg border focus:ring-1 outline-none text-gray-900 dark:text-dark-text text-[15px] transition-all ${
                                            !pCheck.valid
                                                ? 'border-red-400 focus:border-red-500 focus:ring-red-500'
                                                : 'border-gray-200 dark:border-dark-border focus:border-primary-500 focus:ring-primary-500'
                                        }`}
                                        placeholder={t('profile.pronouns_placeholder', 'e.g. she/her, he/him, they/them')}
                                    />
                                    <div className="flex flex-wrap items-center gap-1.5 mt-2">
                                        {PRONOUN_PRESETS.map((preset) => {
                                            const active = isPronounPresetActive(pronouns, preset);
                                            return (
                                                <button
                                                    key={preset}
                                                    type="button"
                                                    onClick={() => setPronouns((prev) => togglePronounPreset(prev, preset))}
                                                    aria-pressed={active}
                                                    className={`px-3 py-1 rounded-full text-[13px] font-medium transition-colors cursor-pointer ${
                                                        active
                                                            ? 'bg-primary-500 text-white hover:bg-primary-600'
                                                            : 'bg-[#eff2f6] dark:bg-dark-surface text-[#405168] dark:text-dark-text hover:bg-[#e4e7eb] dark:hover:bg-dark-hover'
                                                    }`}
                                                >
                                                    {preset}
                                                </button>
                                            );
                                        })}
                                    </div>
                                    <p
                                        className={`text-[12px] mt-1.5 ${
                                            !pCheck.valid
                                                ? 'text-red-500'
                                                : 'text-gray-500 dark:text-dark-text-secondary'
                                        }`}
                                    >
                                        {!pCheck.valid
                                            ? t('profile.pronouns_too_long', {
                                                  max: MAX_PRONOUNS_GRAPHEMES,
                                                  maxBytes: MAX_PRONOUNS_BYTES,
                                                  defaultValue: `Pronouns must be ${MAX_PRONOUNS_GRAPHEMES} characters or fewer (and under ${MAX_PRONOUNS_BYTES} bytes).`,
                                              })
                                            : t('profile.pronouns_hint', {
                                                  max: MAX_PRONOUNS_GRAPHEMES,
                                                  defaultValue: `Choose suggestions or enter your own (up to ${MAX_PRONOUNS_GRAPHEMES} characters).`,
                                              })}
                                    </p>
                                </div>
                            );
                        })()}

                        <div>
                            <label className="block text-[13px] font-bold text-gray-500 dark:text-dark-text-secondary mb-[6px]">
                                {t('profile.description')}
                            </label>
                            <textarea
                                value={description}
                                onChange={(e: React.ChangeEvent<HTMLTextAreaElement>) => setDescription(e.target.value)}
                                className="w-full px-3 py-2.5 bg-gray-50 dark:bg-dark-surface rounded-lg border border-gray-200 dark:border-dark-border focus:border-primary-500 focus:ring-1 focus:ring-primary-500 outline-none text-gray-900 dark:text-dark-text text-[15px] transition-all min-h-[120px] resize-none"
                                placeholder={t('profile.description')}
                            />
                        </div>

                        <div>
                            <div className="flex items-center justify-between mb-[6px]">
                                <label className="flex items-center gap-1.5 text-[13px] font-bold text-gray-500 dark:text-dark-text-secondary">
                                    <FiLink size={14} />
                                    {t('profile.links_title', 'Links')}
                                </label>
                                <span className="text-[12px] text-gray-400 dark:text-dark-text-secondary">
                                    {profileLinks.length} / {MAX_PROFILE_LINKS}
                                </span>
                            </div>
                            <p className="text-[12px] text-gray-500 dark:text-dark-text-secondary mb-3">
                                {t('profile.links_hint', {
                                    max: MAX_PROFILE_LINKS,
                                    defaultValue: `Add up to ${MAX_PROFILE_LINKS} links to websites, newsletters, Patreon, or Ko-fi.`,
                                })}
                            </p>

                            <div className="space-y-2.5">
                                {profileLinks.map((link, index) => (
                                    <div
                                        key={index}
                                        className="p-3 rounded-xl bg-gray-50 dark:bg-dark-surface border border-gray-200 dark:border-dark-border space-y-2"
                                    >
                                        <div className="flex items-center justify-between gap-2">
                                            <span className="text-[12px] font-semibold text-gray-500 dark:text-dark-text-secondary">
                                                #{index + 1}
                                            </span>
                                            <div className="flex items-center gap-1">
                                                <button
                                                    type="button"
                                                    onClick={() => handleMoveLink(index, -1)}
                                                    disabled={index === 0}
                                                    title={t('profile.move_link_up', 'Move link up')}
                                                    className="p-1 rounded-md text-gray-500 hover:text-gray-800 dark:text-dark-text-secondary dark:hover:text-dark-text disabled:opacity-30 cursor-pointer disabled:cursor-default"
                                                >
                                                    <FiChevronUp size={15} />
                                                </button>
                                                <button
                                                    type="button"
                                                    onClick={() => handleMoveLink(index, 1)}
                                                    disabled={index === profileLinks.length - 1}
                                                    title={t('profile.move_link_down', 'Move link down')}
                                                    className="p-1 rounded-md text-gray-500 hover:text-gray-800 dark:text-dark-text-secondary dark:hover:text-dark-text disabled:opacity-30 cursor-pointer disabled:cursor-default"
                                                >
                                                    <FiChevronDown size={15} />
                                                </button>
                                                <button
                                                    type="button"
                                                    onClick={() => handleRemoveLink(index)}
                                                    title={t('profile.remove_link', 'Remove link')}
                                                    className="p-1 rounded-md text-red-500 hover:bg-red-50 dark:hover:bg-red-900/20 cursor-pointer"
                                                >
                                                    <FiTrash2 size={15} />
                                                </button>
                                            </div>
                                        </div>

                                        <input
                                            type="url"
                                            value={link.url}
                                            onChange={(e: React.ChangeEvent<HTMLInputElement>) =>
                                                handleUpdateLink(index, 'url', e.target.value)
                                            }
                                            placeholder={t('profile.link_url_placeholder', 'https://example.com')}
                                            className="w-full px-3 py-2 bg-white dark:bg-dark-bg rounded-lg border border-gray-200 dark:border-dark-border focus:border-primary-500 focus:ring-1 focus:ring-primary-500 outline-none text-gray-900 dark:text-dark-text text-[14px]"
                                        />
                                        <input
                                            type="text"
                                            maxLength={MAX_PROFILE_LINK_TITLE_LENGTH}
                                            value={link.title || ''}
                                            onChange={(e: React.ChangeEvent<HTMLInputElement>) =>
                                                handleUpdateLink(index, 'title', e.target.value)
                                            }
                                            placeholder={t('profile.link_title_placeholder', 'Title (optional)')}
                                            className="w-full px-3 py-2 bg-white dark:bg-dark-bg rounded-lg border border-gray-200 dark:border-dark-border focus:border-primary-500 focus:ring-1 focus:ring-primary-500 outline-none text-gray-900 dark:text-dark-text text-[14px]"
                                        />
                                    </div>
                                ))}
                            </div>

                            {profileLinks.length < MAX_PROFILE_LINKS && (
                                <button
                                    type="button"
                                    onClick={handleAddLink}
                                    className="mt-2.5 inline-flex items-center gap-1.5 px-3.5 py-2 rounded-full text-[13px] font-semibold bg-[#eff2f6] dark:bg-dark-surface hover:bg-[#e4e7eb] dark:hover:bg-dark-hover text-[#405168] dark:text-dark-text transition-colors cursor-pointer"
                                >
                                    <FiPlus size={15} />
                                    {t('profile.add_link', 'Add link')}
                                </button>
                            )}
                        </div>
                    </div>
                </div>
            </div>
            <ImageEditorModal
                isOpen={!!pendingCrop}
                imageSrc={pendingCrop?.src || ''}
                title={pendingCrop?.target === 'avatar' ? 'Edit image' : 'Edit image'}
                aspect={pendingCrop?.target === 'avatar' ? 1 : 3}
                cropShape={pendingCrop?.target === 'avatar' ? 'round' : 'rect'}
                fileName={pendingCrop?.fileName || 'profile-image.jpg'}
                mimeType={pendingCrop?.mimeType || 'image/jpeg'}
                outputWidth={pendingCrop?.target === 'avatar' ? 1000 : 1500}
                outputHeight={pendingCrop?.target === 'avatar' ? 1000 : 500}
                onCancel={() => setPendingCrop(null)}
                onSave={handleCropSave}
            />
        </div>,
        document.body
    );
};

export default EditProfileModal;
