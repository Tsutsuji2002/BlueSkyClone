import React, { useState, useRef, useEffect } from 'react';
import { useAppDispatch } from '../hooks/useAppDispatch';
import { useAppSelector } from '../hooks/useAppSelector';
import { closeCreatePost, closeEditPost, closeQuote } from '../redux/slices/modalsSlice';
import { createPost, updatePost } from '../redux/slices/postsSlice';
import { postApi } from '../redux/api/postApi';
import { showToast } from '../redux/slices/toastSlice';

import Button from '../components/common/Button';
import Avatar from '../components/common/Avatar';
import { FiX, FiImage, FiSmile, FiChevronRight, FiCheck, FiAlertTriangle, FiPlus } from 'react-icons/fi';
import { useTranslation } from 'react-i18next';
import { POST_CHARACTER_LIMIT, ALL_LANGUAGES } from '../constants';
import { detectLanguage } from '../utils/languageDetector';
import EmojiPicker, { EmojiClickData, Theme } from 'emoji-picker-react';
import { PostImage, PostVideo, LinkPreview, PostDraft } from '../types';
import {
    useGetDraftsQuery,
    useCreateDraftMutation,
    useUpdateDraftMutation,
    useDeleteDraftMutation,
} from '../redux/api/draftsApi';
import DraftsModal from './DraftsModal';
import AltTextModal from '../modals/AltTextModal';
import { cn } from '../utils/classNames';
import { getLinkMetadata } from '../utils/linkMetadata';
import ConfirmModal from '../components/common/ConfirmModal';
import { useUserSearch } from '../hooks/useUserSearch';
import MentionSuggester from '../components/common/MentionSuggester';
import RichText from '../components/common/RichText';
import { User } from '../types';
import QuotedPost from '../components/feed/QuotedPost';
import PostInteractionSettingsModal from './PostInteractionSettingsModal';
import LanguagePickerModal from '../components/modals/LanguagePickerModal';
import GifPicker from '../components/common/GifPicker';
import InvitePreviewCard from '../components/messages/InvitePreviewCard';
import { consumePendingComposerFiles } from '../utils/composerMedia';
import {
    MAX_THREAD_SEGMENTS,
    formatThreadNumber,
} from '../utils/threadNumbering';
import { formatEditCountdown, getEditRemainingMs } from '../utils/postEditing';

const CreatePostModal: React.FC = () => {
    const dispatch = useAppDispatch();
    const { t } = useTranslation();
    const createPostState = useAppSelector((state) => state.modals.createPost);
    const isOpen = createPostState.isOpen;
    const editPostState = useAppSelector((state) => state.modals.editPost);
    const quoteState = useAppSelector((state) => state.modals.quote);
    const isEditing = editPostState.isOpen && !!editPostState.post;
    const isQuoting = quoteState.isOpen && !!quoteState.post;
    const postToEdit = editPostState.post;
    const postToQuote = quoteState.post;
    const user = useAppSelector((state) => state.auth.user);
    const isPostLoading = useAppSelector((state) => state.posts.isLoading);

    const [content, setContent] = useState('');
    const [images, setImages] = useState<(PostImage & { file?: File, id?: string })[]>([]);
    const [imageFiles, setImageFiles] = useState<File[]>([]); // Keep for now but we'll use images[].file
    const [video, setVideo] = useState<PostVideo | null>(null);
    const [videoFile, setVideoFile] = useState<File | null>(null);
    const [isVideoProcessing, setIsVideoProcessing] = useState(false);
    const [showEmojiPicker, setShowEmojiPicker] = useState(false);
    const [linkPreview, setLinkPreview] = useState<LinkPreview | null>(null);
    const [isLinkLoading, setIsLinkLoading] = useState(false);
    const [stickyLink, setStickyLink] = useState<string | null>(null);
    const [dismissedLinks, setDismissedLinks] = useState<Set<string>>(new Set());
    const [isAltModalOpen, setIsAltModalOpen] = useState(false);
    const [showConfirm, setShowConfirm] = useState(false);
    const [editingImageIndex, setEditingImageIndex] = useState<number | null>(null);
    const [mentionSearch, setMentionSearch] = useState('');
    const [mentionRange, setMentionRange] = useState<{ start: number, end: number } | null>(null);
    const [mentionActiveIndex, setMentionActiveIndex] = useState(0);

    // Interaction & Language Settings
    const authSettings = useAppSelector((state) => state.auth.settings);
    const [replyRestriction, setReplyRestriction] = useState<string>(authSettings?.defaultReplyRestriction || 'anyone');
    const [allowQuotes, setAllowQuotes] = useState<boolean>(authSettings?.defaultAllowQuotes ?? true);
    const [postLanguage, setPostLanguage] = useState<string>('');
    const [isLanguageManual, setIsLanguageManual] = useState(false);
    const [isInteractionModalOpen, setIsInteractionModalOpen] = useState(false);
    const [isLanguageDropdownOpen, setIsLanguageDropdownOpen] = useState(false);
    const [isLanguageModalOpen, setIsLanguageModalOpen] = useState(false);
    const [showGifPicker, setShowGifPicker] = useState(false);
    const [selectedGifUrl, setSelectedGifUrl] = useState<string | null>(null);
    const [labels, setLabels] = useState<string[]>([]);
    const [isLabelDropdownOpen, setIsLabelDropdownOpen] = useState(false);

    // Multi-post thread segments (additional self-replies after the primary post)
    const [threadSegments, setThreadSegments] = useState<string[]>([]);
    const [isPublishingThread, setIsPublishingThread] = useState(false);

    // Live edit window countdown (Bluesky v1.140.0 5-minute edit rule)
    const [editNowMs, setEditNowMs] = useState(() => Date.now());
    useEffect(() => {
        if (!isOpen || !isEditing || !postToEdit) return;
        setEditNowMs(Date.now());
        const timer = window.setInterval(() => setEditNowMs(Date.now()), 1000);
        return () => window.clearInterval(timer);
    }, [isOpen, isEditing, postToEdit?.id, postToEdit?.createdAt, postToEdit?.editedAt]);
    const editRemainingMs = isEditing ? getEditRemainingMs(postToEdit, editNowMs) : 0;
    const isEditWindowExpired = isEditing && (!!postToEdit?.editedAt || editRemainingMs <= 0);

    // Drafts state
    const [isDraftsOpen, setIsDraftsOpen] = useState(false);
    const [activeDraftId, setActiveDraftId] = useState<string | null>(null);
    const [loadedDraftQuote, setLoadedDraftQuote] = useState<{ uri: string; cid?: string } | null>(null);
    const { data: draftsData } = useGetDraftsQuery({ limit: 50 }, { skip: !isOpen || isEditing || !user });
    const [createDraft, { isLoading: isCreatingDraft }] = useCreateDraftMutation();
    const [updateDraft, { isLoading: isUpdatingDraft }] = useUpdateDraftMutation();
    const [deleteDraft] = useDeleteDraftMutation();
    const isSavingDraft = isCreatingDraft || isUpdatingDraft;
    const draftCount = draftsData?.drafts?.length ?? 0;

    const { results: mentionResults, isLoading: isMentionLoading } = useUserSearch(mentionSearch);

    useEffect(() => {
        setMentionActiveIndex(0);
    }, [mentionSearch, mentionResults.length]);

    const handleTextareaKeyDown = (e: React.KeyboardEvent<HTMLTextAreaElement>) => {
        if (!mentionRange || mentionResults.length === 0) return;

        if (e.key === 'ArrowDown') {
            e.preventDefault();
            setMentionActiveIndex((prev) => (prev + 1) % mentionResults.length);
            return;
        }
        if (e.key === 'ArrowUp') {
            e.preventDefault();
            setMentionActiveIndex((prev) => (prev - 1 + mentionResults.length) % mentionResults.length);
            return;
        }
        if (e.key === 'Enter' || e.key === 'Tab') {
            const picked = mentionResults[mentionActiveIndex] ?? mentionResults[0];
            if (picked) {
                e.preventDefault();
                handleMentionSelect(picked);
            }
            return;
        }
        if (e.key === 'Escape') {
            e.preventDefault();
            e.stopPropagation();
            setMentionSearch('');
            setMentionRange(null);
        }
    };

    const fileInputRef = useRef<HTMLInputElement>(null);
    const textareaRef = useRef<HTMLTextAreaElement>(null);
    const prevContentRef = useRef('');

    // Pre-fill for editing
    useEffect(() => {
        if (isEditing && postToEdit) {
            setContent(postToEdit.content);
            if (postToEdit.media && postToEdit.media.length > 0) {
                const loadedImages = postToEdit.media
                    .filter(m => m.type === 'image' || !m.type)
                    .map(m => ({
                        id: m.id,
                        url: m.url,
                        alt: m.altText || ''
                    }));
                setImages(loadedImages);
            } else if (postToEdit.imageUrls && postToEdit.imageUrls.length > 0) {
                const loadedImages = postToEdit.imageUrls.map(url => ({
                    url: url,
                    alt: ''
                }));
                setImages(loadedImages);
            }

            if (postToEdit.video) {
                setVideo({
                    id: postToEdit.video.id,
                    url: postToEdit.video.url,
                    thumbnail: postToEdit.video.thumbnail,
                    alt: postToEdit.video.alt
                });
            } else if (postToEdit.videoUrl) {
                const videoMedium = postToEdit.media?.find(m => m.type === 'video');
                setVideo({ id: videoMedium?.id, url: postToEdit.videoUrl });
            }

            // Handle GIF
            if (postToEdit.media) {
                const gifMedium = postToEdit.media.find(m => m.type === 'gif');
                if (gifMedium) {
                    setSelectedGifUrl(gifMedium.url);
                }
            }

            if (postToEdit.linkPreview) {
                setLinkPreview(postToEdit.linkPreview);
                setStickyLink(postToEdit.linkPreview.url);
            }

            // Language & Interaction Settings
            setReplyRestriction(postToEdit.replyRestriction || authSettings?.defaultReplyRestriction || 'anyone');
            setAllowQuotes(postToEdit.allowQuotes ?? authSettings?.defaultAllowQuotes ?? true);

            if (postToEdit.language) {
                setPostLanguage(postToEdit.language);
                setIsLanguageManual(true);
            } else {
                setIsLanguageManual(false);
            }

            if (postToEdit.labels) {
                setLabels(postToEdit.labels);
            }
        }
    }, [isEditing, postToEdit, authSettings]);

    // Handle initialContent
    useEffect(() => {
        if (isOpen && !isEditing && !isQuoting && createPostState.initialContent) {
            setContent(createPostState.initialContent);
        }
    }, [isOpen, isEditing, isQuoting, createPostState.initialContent]);

    // Link Detection logic
    useEffect(() => {
        if (!isOpen) return;
        const urlRegex = /(https?:\/\/[^\s]+)/g;
        const matches = (content.match(urlRegex) || []) as string[];
        const prevMatches = (prevContentRef.current.match(urlRegex) || []) as string[];

        const getCounts = (arr: string[]) => {
            const counts: Record<string, number> = {};
            arr.forEach(val => counts[val] = (counts[val] || 0) + 1);
            return counts;
        };

        const currentCounts = getCounts(matches);
        const prevCounts = getCounts(prevMatches);

        const addedLink = matches.find(link => currentCounts[link] > (prevCounts[link] || 0));

        const isPaste = addedLink && (content.length - prevContentRef.current.length > 1);
        const isEnterOrSpace = content.length > 0 && (content.endsWith(' ') || content.endsWith('\n'));
        const isInitialDetection = !linkPreview && addedLink;

        if (addedLink && (isPaste || isEnterOrSpace || isInitialDetection)) {
            if (linkPreview) {
                // Do not replace existing link card based on user request
                return;
            }

            const fetchMetadata = async () => {
                setIsLinkLoading(true);
                const metadata = await getLinkMetadata(addedLink);
                if (metadata) {
                    if (dismissedLinks.has(addedLink)) {
                        setDismissedLinks(prev => {
                            const next = new Set(prev);
                            next.delete(addedLink);
                            return next;
                        });
                    }
                    setStickyLink(addedLink);
                    setLinkPreview(metadata);
                }
                setIsLinkLoading(false);
            };
            fetchMetadata();
        } else if (!stickyLink && matches.length > 0) {
            const firstLink = matches.find(link => !dismissedLinks.has(link));
            if (firstLink && (isPaste || isEnterOrSpace)) {
                const fetchMetadata = async () => {
                    setIsLinkLoading(true);
                    const metadata = await getLinkMetadata(firstLink);
                    if (metadata) {
                        setStickyLink(firstLink);
                        setLinkPreview(metadata);
                    }
                    setIsLinkLoading(false);
                };
                fetchMetadata();
            }
        }

        prevContentRef.current = content;
    }, [content, stickyLink, dismissedLinks, isOpen, linkPreview, setIsLinkLoading]);

    // Language Detection for current post
    useEffect(() => {
        if (!isOpen || isLanguageManual || content.trim().length < 5) return;

        const detected = detectLanguage(content);
        if (detected && detected !== postLanguage) {
            setPostLanguage(detected);
        }
    }, [content, isOpen, isLanguageManual, postLanguage]);

    // Update defaults if they change in settings
    useEffect(() => {
        if (!isEditing && authSettings) {
            setReplyRestriction(authSettings.defaultReplyRestriction || 'anyone');
            setAllowQuotes(authSettings.defaultAllowQuotes ?? true);
        }
    }, [authSettings, isEditing]);

    const handleContentChange = (e: React.ChangeEvent<HTMLTextAreaElement>) => {
        const newValue = e.target.value;
        const cursorPos = e.target.selectionStart;
        setContent(newValue);

        // Mention detection
        const textBeforeCursor = newValue.slice(0, cursorPos);
        const atMatch = textBeforeCursor.match(/@(\w*)$/);

        console.log('Mention Debug:', {
            textBeforeCursor,
            atMatch,
            matched: atMatch ? atMatch[1] : 'none'
        });

        if (atMatch) {
            console.log('Setting mention search to:', atMatch[1]);
            setMentionSearch(atMatch[1]);
            setMentionRange({
                start: cursorPos - atMatch[0].length,
                end: cursorPos
            });
        } else {
            setMentionSearch('');
            setMentionRange(null);
        }
    };

    const handleMentionSelect = (selectedUser: User) => {
        if (mentionRange) {
            const before = content.slice(0, mentionRange.start);
            const after = content.slice(mentionRange.end);
            const handle = selectedUser.handle || selectedUser.username;
            const newContent = `${before}@${handle} ${after}`;
            setContent(newContent);
            setMentionSearch('');
            setMentionRange(null);

            const newCursorPos = mentionRange.start + handle.length + 2; // +1 for @, +1 for space

            // Focus back to textarea after selection and set cursor position
            setTimeout(() => {
                if (textareaRef.current) {
                    textareaRef.current.focus();
                    textareaRef.current.setSelectionRange(newCursorPos, newCursorPos);
                }
            }, 0);
        }
    };

    const handleClose = () => {
        const hasSegmentContent = threadSegments.some(seg => seg.trim().length > 0);
        const hasContent = content.trim().length > 0 || hasSegmentContent || images.length > 0 || !!video || !!selectedGifUrl || !!linkPreview || !!loadedDraftQuote;

        if (hasContent) {
            setShowConfirm(true);
        } else {
            performClose();
        }
    };

    const handleSelectDraft = (draft: PostDraft) => {
        const firstPost = draft.posts?.[0];
        setActiveDraftId(draft.id);
        setContent(firstPost?.text || '');
        setImages([]);
        setImageFiles([]);
        setVideo(null);
        setVideoFile(null);
        setSelectedGifUrl(null);
        setLabels(firstPost?.labels ?? []);
        setReplyRestriction(firstPost?.replyRestriction || authSettings?.defaultReplyRestriction || 'anyone');
        setAllowQuotes(firstPost?.allowQuotes ?? authSettings?.defaultAllowQuotes ?? true);
        if (firstPost?.langs && firstPost.langs.length > 0) {
            setPostLanguage(firstPost.langs[0]);
            setIsLanguageManual(true);
        } else {
            setPostLanguage('');
            setIsLanguageManual(false);
        }
        if (firstPost?.externalUrl) {
            setStickyLink(firstPost.externalUrl);
            let domain = firstPost.externalUrl;
            try {
                domain = new URL(firstPost.externalUrl).hostname.replace(/^www\./i, '');
            } catch {
                // Keep raw URL as fallback domain label
            }
            setLinkPreview({
                url: firstPost.externalUrl,
                domain,
                title: firstPost.externalTitle || firstPost.externalUrl,
                description: firstPost.externalDescription || '',
            });
        } else {
            setStickyLink(null);
            setLinkPreview(null);
        }
        if (firstPost?.quoteUri) {
            setLoadedDraftQuote({ uri: firstPost.quoteUri, cid: firstPost.quoteCid });
        } else {
            setLoadedDraftQuote(null);
        }
        setIsDraftsOpen(false);
    };

    const handleSaveDraft = async () => {
        if (isSavingDraft) return;
        const quoteUri = isQuoting ? (postToQuote?.uri || postToQuote?.id) : loadedDraftQuote?.uri;
        const quoteCid = isQuoting ? postToQuote?.cid : loadedDraftQuote?.cid;
        const payload = {
            text: content,
            langs: postLanguage ? [postLanguage] : undefined,
            labels: labels.length > 0 ? labels : undefined,
            replyRestriction,
            allowQuotes,
            externalUrl: linkPreview?.url || undefined,
            externalTitle: linkPreview?.title || undefined,
            externalDescription: linkPreview?.description || undefined,
            quoteUri: quoteUri || undefined,
            quoteCid: quoteCid || undefined,
            deviceName: 'Web',
        };

        if (!payload.text.trim() && !payload.externalUrl && !payload.quoteUri) {
            dispatch(showToast({ message: t('drafts.media_not_saved_note', 'Attached images, videos, or GIFs aren\'t saved in drafts yet — add some text to save a draft.'), type: 'info' }));
            setShowConfirm(false);
            return;
        }

        try {
            if (activeDraftId) {
                await updateDraft({ id: activeDraftId, body: payload }).unwrap();
                dispatch(showToast({ message: t('drafts.updated_toast', 'Draft updated.'), type: 'success' }));
            } else {
                await createDraft(payload).unwrap();
                dispatch(showToast({ message: t('drafts.saved_toast', 'Draft saved.'), type: 'success' }));
            }
            setShowConfirm(false);
            performClose();
        } catch (error) {
            const msg =
                (error as { data?: { message?: string }; message?: string })?.data?.message ||
                t('drafts.save_error', 'Failed to save draft.');
            dispatch(showToast({ message: msg, type: 'error' }));
        }
    };

    const performClose = () => {
        if (isEditing) {
            dispatch(closeEditPost());
        } else if (isQuoting) {
            dispatch(closeQuote());
        } else {
            dispatch(closeCreatePost());
        }
        setContent('');
        setImages([]);
        setImageFiles([]);
        setVideo(null);
        setVideoFile(null);
        setLinkPreview(null);
        setStickyLink(null);
        setDismissedLinks(new Set());
        setShowEmojiPicker(false);
        setIsVideoProcessing(false);
        setSelectedGifUrl(null);
        setShowGifPicker(false);
        setReplyRestriction(authSettings?.defaultReplyRestriction || 'anyone');
        setAllowQuotes(authSettings?.defaultAllowQuotes ?? true);
        setPostLanguage('');
        setIsLanguageManual(false);
        setLabels([]);
        setIsLabelDropdownOpen(false);
        setIsDraftsOpen(false);
        setActiveDraftId(null);
        setLoadedDraftQuote(null);
        setThreadSegments([]);
        setIsPublishingThread(false);
        setShowConfirm(false);
        consumePendingComposerFiles();
    };

    const settings = useAppSelector((state) => state.auth.settings);

    const handleAddThreadSegment = () => {
        if (isEditing || threadSegments.length >= MAX_THREAD_SEGMENTS - 1) return;
        setThreadSegments((prev) => [...prev, '']);
    };

    const handleUpdateThreadSegment = (idx: number, value: string) => {
        setThreadSegments((prev) => prev.map((seg, i) => (i === idx ? value : seg)));
    };

    const handleRemoveThreadSegment = (idx: number) => {
        setThreadSegments((prev) => prev.filter((_, i) => i !== idx));
    };

    const handleSubmit = async () => {
        if (isPostLoading || isPublishingThread || (!content.trim() && images.length === 0 && !video && !selectedGifUrl) || !user) return;

        // Enforce Alt Text
        if (settings?.requireAltText && images.length > 0) {
            const missingAlt = images.some(img => !img.alt?.trim());
            if (missingAlt) {
                dispatch(showToast({ message: t('post.alt_text_required'), type: 'error' }));
                return;
            }
        }

        const nonEmptyFollowUps = isEditing ? [] : threadSegments.filter(seg => seg.trim().length > 0);
        const totalThreadPosts = 1 + nonEmptyFollowUps.length;

        try {
            if (isEditing && postToEdit) {
                if (postToEdit.editedAt) {
                    dispatch(showToast({ message: t('post.edit_already_used', 'Posts can only be edited once.'), type: 'error' }));
                    return;
                }
                if (getEditRemainingMs(postToEdit, Date.now()) <= 0) {
                    dispatch(showToast({ message: t('post.edit_window_expired', 'The 5-minute edit window has expired.'), type: 'error' }));
                    return;
                }

                const existingMediaIdsToKeep: string[] = [
                    ...images.filter(img => !img.file && img.id).map(img => img.id as string),
                    ...(video?.id ? [video.id as string] : []),
                    ...((postToEdit.media || []).filter(m => m.type === 'gif' && m.id).map(m => m.id as string))
                ];
                const altTexts = images.map(img => img.alt || '');

                const updated = await dispatch(updatePost({
                    id: postToEdit.tid || postToEdit.id,
                    content,
                    linkPreview: linkPreview || undefined,
                    existingMediaIdsToKeep: existingMediaIdsToKeep.length > 0 ? existingMediaIdsToKeep : undefined,
                    altTexts: altTexts.length > 0 ? altTexts : undefined,
                    labels: labels.length > 0 ? labels : undefined,
                })).unwrap();
                dispatch(postApi.util.invalidateTags([
                    ...(updated?.uri ? [{ type: 'Post' as const, id: updated.uri }] : []),
                    { type: 'Post' as const, id: 'DETAILS' },
                    { type: 'Feed' as const, id: 'TIMELINE' },
                    { type: 'Feed' as const, id: 'USER_POSTS' },
                ]));
                dispatch(showToast({ message: t('post.updated_success', 'Post updated successfully'), type: 'success' }));
            } else {
                const mediaFiles = images.filter(img => img.file).map(img => img.file as File);

                if (nonEmptyFollowUps.length > 0) {
                    setIsPublishingThread(true);
                }

                const firstPost = await dispatch(createPost({
                    content,
                    mediaFiles: mediaFiles.length > 0 ? mediaFiles : undefined,
                    videoFile: videoFile || undefined,
                    linkPreview: linkPreview || undefined,
                    gifUrl: selectedGifUrl || undefined,
                    labels: labels.length > 0 ? labels : undefined,
                    quotePostId: isQuoting ? (postToQuote?.uri || postToQuote?.id) : loadedDraftQuote?.uri,
                    replyRestriction, // Add interaction settings
                    allowQuotes,      // Add interaction settings
                })).unwrap();

                if (nonEmptyFollowUps.length > 0) {
                    const rootId = firstPost.uri || firstPost.id;
                    let prevId = rootId;

                    for (let i = 0; i < nonEmptyFollowUps.length; i++) {
                        const segContent = nonEmptyFollowUps[i];

                        try {
                            const createdSeg = await dispatch(createPost({
                                content: segContent,
                                replyToPostId: prevId,
                                rootPostId: rootId,
                                replyRestriction,
                                allowQuotes,
                            })).unwrap();
                            prevId = createdSeg.uri || createdSeg.id;
                        } catch {
                            const remaining = nonEmptyFollowUps.slice(i);
                            setContent(remaining[0] || '');
                            setThreadSegments(remaining.slice(1));
                            setImages([]);
                            setImageFiles([]);
                            setVideo(null);
                            setVideoFile(null);
                            setSelectedGifUrl(null);
                            setLinkPreview(null);
                            setIsPublishingThread(false);
                            dispatch(showToast({
                                message: t('post.thread_partial_error', {
                                    posted: i + 1,
                                    total: totalThreadPosts,
                                    defaultValue: `Posted ${i + 1} of ${totalThreadPosts} posts. Remaining segments were kept so you can retry.`,
                                }),
                                type: 'error',
                            }));
                            return;
                        }
                    }
                }

                if (activeDraftId) {
                    void deleteDraft(activeDraftId);
                }
                dispatch(showToast({ message: t('post.created_success'), type: 'success' }));
            }
            performClose();
        } catch (error: any) {
            setIsPublishingThread(false);
            const errMsg = typeof error === 'string' ? error : error?.message;
            dispatch(showToast({ message: errMsg || t('common.failed_to_create'), type: 'error' }));
        }
    };

    const handleDismissLink = () => {
        if (stickyLink) {
            setDismissedLinks(prev => new Set(prev).add(stickyLink));
            setStickyLink(null);
            setLinkPreview(null);
        }
    };

    const handleImageClick = () => {
        fileInputRef.current?.click();
    };

    const processSelectedFiles = (fileList: File[]) => {
        const imageFilesToProcess: File[] = [];
        fileList.forEach((file) => {
            if (file.type.startsWith('video/')) {
                if (images.length > 0 || video) return; // Only one video or images

                // Check file size (300MB Limit)
                const MAX_SIZE = 300 * 1024 * 1024; // 300MB
                if (file.size > MAX_SIZE) {
                    dispatch(showToast({ message: t('post.video_too_large', 'Video too large (Max 300MB)'), type: 'error' }));
                    return;
                }

                // Check video duration (10 Minutes / 600s Max)
                const MAX_DURATION = 600; // 10 minutes in seconds
                const tempVideo = document.createElement('video');
                tempVideo.preload = 'metadata';
                const objectUrl = URL.createObjectURL(file);
                tempVideo.src = objectUrl;
                tempVideo.onloadedmetadata = () => {
                    if (tempVideo.duration > MAX_DURATION) {
                        URL.revokeObjectURL(objectUrl);
                        dispatch(showToast({ message: t('post.video_too_long', 'Video exceeds 10 minutes maximum duration'), type: 'error' }));
                        return;
                    }
                    setVideoFile(file);
                    setVideo({ url: objectUrl });
                };
                return;
            }

            if (file.type.startsWith('image/')) {
                imageFilesToProcess.push(file);
            }
        });

        if (imageFilesToProcess.length > 0) {
            imageFilesToProcess.forEach((file) => {
                const reader = new FileReader();
                reader.onloadend = () => {
                    setImages((prev) => {
                        if (prev.length >= 4) return prev;
                        return [...prev, { url: reader.result as string, file, alt: '' }].slice(0, 4);
                    });
                };
                reader.readAsDataURL(file);
            });
        }
    };

    // Handle media sent from prompt bar or quick picker
    useEffect(() => {
        if (!isOpen) return;

        const pending = consumePendingComposerFiles();
        if (pending.length > 0) {
            processSelectedFiles(pending);
        }

        const handleMediaEvent = (e: Event) => {
            const customEvent = e as CustomEvent<{ files: File[] }>;
            if (customEvent.detail?.files && customEvent.detail.files.length > 0) {
                processSelectedFiles(customEvent.detail.files);
            }
        };

        window.addEventListener('bsky:add-composer-media', handleMediaEvent);
        return () => {
            window.removeEventListener('bsky:add-composer-media', handleMediaEvent);
        };
    }, [isOpen]);

    const handleFileChange = (event: React.ChangeEvent<HTMLInputElement>) => {
        const files = event.target.files;
        if (files && files.length > 0) {
            processSelectedFiles(Array.from(files));
            event.target.value = '';
        }
    };


    const handleRemoveImage = (index: number) => {
        setImages(images.filter((_, i) => i !== index));
    };

    const openAltModal = (index: number) => {
        setEditingImageIndex(index);
        setIsAltModalOpen(true);
    };

    const saveAltText = (alt: string) => {
        if (editingImageIndex !== null) {
            setImages(prev => prev.map((img, i) =>
                i === editingImageIndex ? { ...img, alt } : img
            ));
        }
        setIsAltModalOpen(false);
    };

    const onEmojiClick = (emojiData: EmojiClickData) => {
        setContent((prev) => prev + emojiData.emoji);
        setShowEmojiPicker(false);
    };

    if (!isOpen) return null;

    const activeThreadCount = isEditing ? 1 : 1 + threadSegments.length;
    const isThreadMode = !isEditing && threadSegments.length > 0;
    const remainingChars = POST_CHARACTER_LIMIT - content.length;
    const hasOverLimitSegment = isThreadMode && threadSegments.some((seg) => seg.length > POST_CHARACTER_LIMIT);
    const isOverLimit = remainingChars < 0 || hasOverLimitSegment;
    const isBusyPublishing = isPostLoading || isPublishingThread;

    return (
        <>
            {/* Main Modal */}
            <div className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-black/60" onClick={isPostLoading ? undefined : handleClose}>
                <div
                    className={cn(
                        "bg-white dark:bg-dark-surface rounded-[14px] border border-gray-200 dark:border-dark-border w-full max-w-[600px] shadow-2xl flex flex-col relative",
                        isPostLoading && "pointer-events-none"
                    )}
                    style={{ maxHeight: 'min(90vh, 720px)' }}
                    onClick={e => e.stopPropagation()}
                >
                    {/* Header: Cancel | Drafts | Post */}
                    <div className="flex items-center justify-between px-4 py-3 flex-shrink-0">
                        <button
                            onClick={handleClose}
                            disabled={isPostLoading}
                            className={cn(
                                "text-[15px] font-bold transition-colors",
                                isPostLoading
                                    ? "text-gray-400 cursor-not-allowed"
                                    : "text-[#1d9bf0] hover:text-[#60b8f5]"
                            )}
                        >
                            {t('common.cancel', 'Cancel')}
                        </button>
                        {!isEditing ? (
                            <button
                                type="button"
                                onClick={() => setIsDraftsOpen(true)}
                                disabled={isPostLoading}
                                className="inline-flex items-center gap-1.5 text-[15px] font-bold text-[#006AFF] hover:bg-[#e5f0ff] dark:hover:bg-primary-900/20 px-3 py-1 rounded-full transition-colors cursor-pointer disabled:opacity-50"
                            >
                                <span>{t('drafts.title', 'Drafts')}</span>
                                {draftCount > 0 && (
                                    <span className="text-[12px] leading-none font-semibold px-1.5 py-0.5 rounded-full bg-[#eff2f6] dark:bg-dark-bg text-[#405168] dark:text-dark-text-secondary">
                                        {draftCount}
                                    </span>
                                )}
                            </button>
                        ) : (
                            <span className="text-[15px] font-bold text-gray-400">{t('post.edit_post', 'Edit post')}</span>
                        )}
                        <div className="flex items-center gap-3">
                            {(isVideoProcessing || isPostLoading) && (
                                <div className="flex items-center gap-2 text-sm text-gray-500 animate-pulse">
                                    <div className="w-4 h-4 rounded-full border-2 border-[#1d9bf0] border-t-transparent animate-spin" />
                                    <span>
                                        {isPostLoading
                                            ? (isEditing ? t('common.saving', 'Saving…') : t('common.posting', 'Posting…'))
                                            : t('post.video_processing')
                                        }
                                    </span>
                                </div>
                            )}
                            <button
                                onClick={handleSubmit}
                                disabled={(!content.trim() && images.length === 0 && !video && !selectedGifUrl) || isOverLimit || isBusyPublishing || isEditWindowExpired}
                                className="px-[18px] py-[6px] rounded-full text-[14px] font-bold transition-all bg-[#1d9bf0] text-white hover:bg-[#1a8cd8] disabled:opacity-50 disabled:cursor-not-allowed"
                            >
                                {isBusyPublishing
                                    ? (isEditing ? t('common.saving', 'Saving…') : t('common.posting', 'Posting…'))
                                    : isEditing
                                        ? t('common.save', 'Save')
                                        : isThreadMode
                                            ? t('post.post_all', 'Post all')
                                            : t('common.post_verb', 'Post')}
                            </button>
                        </div>
                    </div>

                    {/* Loading Overlay */}
                    {isPostLoading && (
                        <div className="absolute inset-0 bg-white/70 dark:bg-black/70 backdrop-blur-sm z-50 flex items-center justify-center rounded-[14px]">
                            <div className="flex flex-col items-center gap-3">
                                <div className="w-12 h-12 rounded-full border-4 border-[#1d9bf0] border-t-transparent animate-spin" />
                                <p className="text-[15px] font-semibold text-gray-700 dark:text-gray-200">
                                    {isEditing ? t('common.saving', 'Saving…') : t('common.posting', 'Posting…')}
                                </p>
                                <p className="text-[13px] text-gray-500 dark:text-gray-400">
                                    {isEditing
                                        ? t('post.updating_post', 'Updating your post...')
                                        : t('post.processing_image', 'Processing image, please wait...')}
                                </p>
                            </div>
                        </div>
                    )}

                    <div className="px-4 pt-3 pb-2 overflow-y-auto flex-1">
                        {isEditing && (
                            <div
                                className={cn(
                                    "mb-3 px-3 py-2 rounded-[10px] border text-[13px] leading-[17px]",
                                    isEditWindowExpired
                                        ? "bg-red-50 border-red-200 text-red-700 dark:bg-red-950/30 dark:border-red-900 dark:text-red-300"
                                        : "bg-[#EFF5FF] border-[#DCE2EA] text-[#232E3E] dark:bg-blue-950/30 dark:border-dark-border dark:text-blue-200"
                                )}
                            >
                                <div className="font-semibold">
                                    {isEditWindowExpired
                                        ? t('post.edit_window_expired', 'The 5-minute edit window has expired.')
                                        : t('post.edit_window_banner', {
                                              time: formatEditCountdown(editRemainingMs),
                                              defaultValue: `Edit available for ${formatEditCountdown(editRemainingMs)} · You can edit this post once.`,
                                          })}
                                </div>
                                {!isEditWindowExpired && (images.length > 0 || video || selectedGifUrl) && (
                                    <div className="text-[12px] text-[#405168] dark:text-[#8798B0] mt-0.5">
                                        {t('post.edit_media_locked', 'Attached media cannot be changed when editing. You can still update text and alt text.')}
                                    </div>
                                )}
                            </div>
                        )}
                        <div className="flex gap-3">
                            <Avatar src={user?.avatar} alt={user?.displayName || 'User'} size="md" />

                            <div className="flex-1 min-w-0">

                                <textarea
                                    ref={textareaRef}
                                    value={content}
                                    onChange={handleContentChange}
                                    onKeyDown={handleTextareaKeyDown}
                                    placeholder={t('common.whats_new', "What's up?")}
                                    className="w-full min-h-[120px] py-2 text-[20px] bg-transparent border-none resize-none focus:outline-none text-gray-900 dark:text-white placeholder-gray-500"
                                    autoFocus
                                />


                                {content.trim().length > 0 && (content.includes('@') || content.includes('http')) && (
                                    <div className="mt-2 mb-4 p-3 bg-blue-50/30 dark:bg-primary-900/5 rounded-xl border border-blue-100/50 dark:border-primary-800/20">
                                        <div className="text-[11px] font-bold text-primary-500 uppercase tracking-wider mb-2 opacity-70">
                                            {t('post.preview')}
                                        </div>
                                        <RichText
                                            content={content}
                                            facets={isEditing ? postToEdit?.facets : undefined}
                                            className="text-[16px] text-gray-800 dark:text-dark-text leading-normal break-words whitespace-pre-wrap"
                                        />
                                    </div>
                                )}

                                {content.match(/#(\w+)/g) && (
                                    <div className="flex flex-wrap gap-2 mb-4">
                                        {(content.match(/#(\w+)/g) || []).map((tag, i) => (
                                            <span key={i} className="px-2 py-0.5 bg-primary-100 dark:bg-primary-900/30 text-primary-600 dark:text-primary-400 text-xs font-bold rounded-md">
                                                {tag}
                                            </span>
                                        ))}
                                    </div>
                                )}

                                {mentionRange && (
                                    <MentionSuggester
                                        users={mentionResults}
                                        isLoading={isMentionLoading}
                                        onSelect={handleMentionSelect}
                                        activeIndex={mentionActiveIndex}
                                        onHoverIndex={setMentionActiveIndex}
                                    />
                                )}

                                {isQuoting && postToQuote && (
                                    <div className="mt-4 mb-2">
                                        <QuotedPost post={postToQuote} isCard={false} />
                                    </div>
                                )}


                                {/* Link Preview (Only if no images/video) */}
                                {isLinkLoading && !video && images.length === 0 && (
                                    <div className="mb-4 h-[100px] rounded-xl border border-gray-100 dark:border-dark-border animate-pulse flex items-center p-4 gap-4">
                                        <div className="w-16 h-16 bg-gray-200 dark:bg-dark-border rounded-lg" />
                                        <div className="flex-1 space-y-3">
                                            <div className="h-4 bg-gray-200 dark:bg-dark-border rounded w-3/4" />
                                            <div className="h-3 bg-gray-200 dark:bg-dark-border rounded w-1/2" />
                                        </div>
                                    </div>
                                )}

                                {linkPreview && images.length === 0 && !video && !isLinkLoading && (
                                    <div className="mb-4 overflow-hidden relative">
                                        <button
                                            onClick={handleDismissLink}
                                            className="absolute top-2 right-2 z-20 p-1.5 bg-black/50 hover:bg-black/70 text-white rounded-full transition-colors"
                                        >
                                            <FiX size={16} />
                                        </button>

                                        {/* Special handling for chat invite links */}
                                        {(linkPreview.url.includes('/chat/') || linkPreview.url.includes('/messages/join/')) ? (
                                            <div className="p-0">
                                                <InvitePreviewCard
                                                    participants={createPostState.chatMetadata?.participants || []}
                                                    inviteLink={linkPreview.url}
                                                    name={createPostState.chatMetadata?.groupName || linkPreview.title}
                                                />
                                            </div>
                                        ) : (
                                            <div className="rounded-xl border border-gray-200 dark:border-dark-border overflow-hidden relative bg-white dark:bg-dark-surface group shadow-sm hover:shadow-md transition-shadow">
                                                <a
                                                    href={linkPreview.url}
                                                    target="_blank"
                                                    rel="noopener noreferrer"
                                                    className="block h-full transition-opacity"
                                                >
                                                    {linkPreview.image ? (
                                                        <div className="flex flex-col h-[360px]">
                                                            <div className="h-[240px] w-full bg-gray-100 dark:bg-dark-border relative overflow-hidden">
                                                                <img
                                                                    src={linkPreview.image}
                                                                    alt=""
                                                                    className="w-full h-full object-cover group-hover:scale-105 transition-transform duration-700"
                                                                />
                                                            </div>
                                                            <div className="p-4 flex-1 flex flex-col justify-center border-t border-gray-100 dark:border-dark-border">
                                                                <div className="flex items-center gap-1.5 text-[12px] font-bold text-gray-500 dark:text-dark-text-secondary uppercase tracking-tight mb-1">
                                                                    <span className="truncate">{linkPreview.domain}</span>
                                                                </div>
                                                                <h3 className="font-bold text-[16px] leading-snug text-gray-900 dark:text-dark-text mb-1 line-clamp-1">{linkPreview.title}</h3>
                                                                <p className="text-[14px] leading-normal text-gray-500 dark:text-dark-text-secondary line-clamp-2">{linkPreview.description}</p>
                                                            </div>
                                                        </div>
                                                    ) : (
                                                        <div className="flex flex-col h-[100px] p-4 justify-center">
                                                            <div className="flex items-center gap-1.5 text-[12px] font-bold text-gray-500 dark:text-dark-text-secondary uppercase tracking-tight mb-1">
                                                                <span className="truncate">{linkPreview.domain}</span>
                                                            </div>
                                                            <h3 className="font-bold text-[16px] leading-snug text-gray-900 dark:text-dark-text mb-1 line-clamp-1">{linkPreview.title}</h3>
                                                            <p className="text-[14px] leading-normal text-gray-500 dark:text-dark-text-secondary line-clamp-1">{linkPreview.description}</p>
                                                        </div>
                                                    )}
                                                </a>
                                            </div>
                                        )}
                                    </div>
                                )}

                                {/* Media Previews (Consolidated) */}
                                {(images.length > 0 || video) && (
                                    <div className="mb-4">
                                        {video ? (
                                            <div className="relative aspect-video rounded-2xl overflow-hidden bg-black group">
                                                <video src={video.url} className="w-full h-full object-contain" controls />
                                                {!isEditing && (
                                                    <button
                                                        onClick={() => setVideo(null)}
                                                        className="absolute top-2 right-2 p-1.5 bg-black/60 hover:bg-black/80 text-white rounded-full transition-colors z-10"
                                                    >
                                                        <FiX size={18} />
                                                    </button>
                                                )}
                                                <div className="absolute bottom-4 left-4 flex items-center gap-2 bg-black/60 px-3 py-1.5 rounded-full text-white text-sm backdrop-blur-sm shadow-lg">
                                                    <FiSmile size={14} />
                                                    <span>{t('post.captions_alt_text')}</span>
                                                </div>
                                            </div>
                                        ) : (
                                            <div>
                                                <div className={cn(
                                                    "grid gap-2 rounded-2xl overflow-hidden max-h-[400px] overflow-y-auto",
                                                    images.length === 1 && "grid-cols-1",
                                                    images.length >= 2 && "grid-cols-2"
                                                )}>
                                                    {images.map((img, idx) => (
                                                        <div key={idx} className="relative aspect-video group">
                                                            <img src={img.url} alt="" className="w-full h-full object-cover" />
                                                            {!isEditing && (
                                                                <button
                                                                    onClick={() => handleRemoveImage(idx)}
                                                                    className="absolute top-2 right-2 p-1.5 bg-black/60 hover:bg-black/80 text-white rounded-full transition-colors"
                                                                >
                                                                    <FiX size={18} />
                                                                </button>
                                                            )}
                                                            <button
                                                                onClick={() => openAltModal(idx)}
                                                                className={cn(
                                                                    "absolute bottom-2 left-2 px-2 py-1 rounded font-bold text-[11px] transition-colors",
                                                                    img.alt ? "bg-primary-500 text-white" : "bg-black/60 text-white hover:bg-black/80"
                                                                )}
                                                            >
                                                                ALT
                                                            </button>
                                                        </div>
                                                    ))}
                                                </div>
                                                {images.length > 4 && (
                                                    <div className="mt-2 py-2 px-3 bg-gray-50 dark:bg-dark-bg/50 text-[12px] text-gray-500 dark:text-dark-text-secondary rounded-xl flex items-center gap-2 border border-gray-100 dark:border-dark-border">
                                                        <FiImage size={14} />
                                                        <span>{t('post.images_selected', { count: images.length })}</span>
                                                    </div>
                                                )}
                                            </div>
                                        )}
                                    </div>
                                )}

                                {selectedGifUrl && (
                                    <div className="mb-4 relative rounded-2xl overflow-hidden bg-gray-100 dark:bg-dark-surface aspect-video">
                                        <img src={selectedGifUrl} alt="Selected GIF" className="w-full h-full object-contain" />
                                        {!isEditing && (
                                            <button
                                                onClick={() => setSelectedGifUrl(null)}
                                                className="absolute top-2 right-2 p-1.5 bg-black/60 hover:bg-black/80 text-white rounded-full transition-colors z-10"
                                            >
                                                <FiX size={18} />
                                            </button>
                                        )}
                                        <div className="absolute bottom-2 left-2 px-1.5 py-0.5 bg-black/60 text-white rounded font-bold text-[10px]">
                                            GIF
                                        </div>
                                    </div>
                                )}

                                {/* Interaction Settings */}
                                <div className="mt-4 mb-2 flex items-center gap-2 flex-wrap">
                                    <button
                                        onClick={() => setIsInteractionModalOpen(true)}
                                        className="flex items-center gap-1.5 px-3 py-1.5 rounded-full text-[13px] font-bold border border-gray-700 text-gray-300 hover:bg-gray-800 transition-colors"
                                    >
                                        <FiSmile size={13} className="text-gray-400" />
                                        <span>{replyRestriction === 'anyone' && allowQuotes ? t('post.anyone_can_interact', 'Anyone can interact') : t('post.interaction_limited', 'Interaction limited')}</span>
                                        <FiChevronRight size={12} className="ml-0.5 rotate-90 opacity-40" />
                                    </button>
                                    {isThreadMode && (
                                        <span className="inline-flex items-center px-2 py-0.5 rounded-full bg-[#EFF2F6] dark:bg-dark-bg text-[#405168] dark:text-[#8798B0] text-[12px] font-semibold tabular-nums">
                                            {formatThreadNumber(1, activeThreadCount)}
                                        </span>
                                    )}
                                </div>
                            </div>
                        </div>

                        {/* Additional Thread Segments */}
                        {isThreadMode && (
                            <div className="mt-2 space-y-3">
                                {threadSegments.map((seg, idx) => {
                                    const segNumber = idx + 2;
                                    const segRemaining = POST_CHARACTER_LIMIT - seg.length;
                                    const segOver = segRemaining < 0;

                                    return (
                                        <div key={idx} className="flex gap-3 relative pt-3 border-t border-gray-200 dark:border-dark-border/70">
                                            <div className="flex flex-col items-center flex-shrink-0">
                                                <div className="w-[2px] h-3 -mt-3 mb-1 bg-gray-200 dark:bg-dark-border" />
                                                <Avatar src={user?.avatar} alt={user?.displayName || 'User'} size="md" />
                                            </div>
                                            <div className="flex-1 min-w-0">
                                                <div className="flex items-center justify-between mb-1">
                                                    <div className="flex items-center gap-2">
                                                        <span className="inline-flex items-center px-2 py-0.5 rounded-full bg-[#EFF2F6] dark:bg-dark-bg text-[#405168] dark:text-[#8798B0] text-[11px] font-semibold tabular-nums">
                                                            {formatThreadNumber(segNumber, activeThreadCount)}
                                                        </span>
                                                        <span className={cn('text-[12px] tabular-nums', segOver ? 'text-red-500 font-bold' : segRemaining <= 20 ? 'text-yellow-500' : 'text-gray-400')}>
                                                            {segRemaining}
                                                        </span>
                                                    </div>
                                                    <button
                                                        type="button"
                                                        aria-label={t('post.remove_thread_post', 'Remove post from thread')}
                                                        onClick={() => handleRemoveThreadSegment(idx)}
                                                        className="p-1 rounded-full text-gray-400 hover:text-red-500 hover:bg-red-500/10 transition-colors cursor-pointer"
                                                    >
                                                        <FiX size={16} />
                                                    </button>
                                                </div>
                                                <textarea
                                                    value={seg}
                                                    onChange={(e) => handleUpdateThreadSegment(idx, e.target.value)}
                                                    placeholder={t('post.add_another_post', 'Add another post')}
                                                    className="w-full min-h-[72px] py-1 text-[17px] bg-transparent border-none resize-none focus:outline-none text-gray-900 dark:text-white placeholder-gray-500"
                                                />
                                            </div>
                                        </div>
                                    );
                                })}
                            </div>
                        )}
                    </div>

                    {/* Footer Toolbar */}
                    <div className="px-2 py-2 border-t border-gray-800 flex items-center justify-between flex-shrink-0">
                        <div className="flex items-center">
                            <input type="file" ref={fileInputRef} onChange={handleFileChange} className="hidden" accept="image/*,video/*" multiple />
                            <button
                                onClick={() => { handleImageClick(); setShowEmojiPicker(false); setShowGifPicker(false); }}
                                disabled={isEditing || images.length >= 20 || !!video || !!selectedGifUrl}
                                className="p-2.5 rounded-full text-[#1d9bf0] hover:bg-[#1d9bf0]/10 transition-colors disabled:opacity-40"
                            ><FiImage size={20} strokeWidth={2.5} /></button>
                            <button
                                onClick={() => { setShowGifPicker(!showGifPicker); setShowEmojiPicker(false); }}
                                disabled={isEditing || images.length > 0 || !!video || !!selectedGifUrl}
                                className="px-2.5 py-2.5 rounded-full text-[#1d9bf0] hover:bg-[#1d9bf0]/10 transition-colors font-bold text-[14px] leading-none disabled:opacity-40"
                            >GIF</button>
                            <button
                                onClick={() => { setShowEmojiPicker(!showEmojiPicker); setShowGifPicker(false); }}
                                className="p-2.5 rounded-full text-[#1d9bf0] hover:bg-[#1d9bf0]/10 transition-colors"
                            ><FiSmile size={20} strokeWidth={2.5} /></button>
                            <div className="relative">
                                <button
                                    onClick={() => { setIsLabelDropdownOpen(!isLabelDropdownOpen); setShowEmojiPicker(false); setShowGifPicker(false); }}
                                    className={cn(
                                        "p-2.5 rounded-full transition-colors flex items-center gap-1",
                                        labels.length > 0 ? "text-[#f45d48] bg-[#f45d48]/10" : "text-[#1d9bf0] hover:bg-[#1d9bf0]/10"
                                    )}
                                    title={t('post.content_warning', 'Content Warning')}
                                >
                                    <FiAlertTriangle size={20} strokeWidth={2.5} />
                                    {labels.length > 0 && <span className="text-[11px] font-bold">CW</span>}
                                </button>
                                {isLabelDropdownOpen && (
                                    <div className="absolute bottom-full left-0 mb-2 w-64 bg-white dark:bg-[#1e2028] border border-gray-200 dark:border-gray-700 rounded-2xl shadow-2xl overflow-hidden z-[65]">
                                        <div className="p-3 border-b border-gray-200 dark:border-gray-700">
                                            <h3 className="text-[13px] font-bold text-gray-500 dark:text-gray-300 uppercase tracking-wider">{t('post.content_warning', 'Content Warning')}</h3>
                                            <p className="text-[11px] text-gray-400 mt-1">{t('post.cw_description', 'Add a warning label to your post.')}</p>
                                        </div>
                                        <div className="p-1 space-y-0.5">
                                            {[
                                                { id: 'sexual', label: 'Suggestive', desc: 'Sexually suggestive content' },
                                                { id: 'porn', label: 'Adult', desc: 'Explicit sexual content' },
                                                { id: 'graphic-media', label: 'Violence', desc: 'Graphic violence or gore' },
                                                { id: 'nudity', label: 'Nudity', desc: 'Non-sexual nudity' }
                                            ].map(opt => (
                                                <button
                                                    key={opt.id}
                                                    onClick={() => {
                                                        setLabels(prev => prev.includes(opt.id) ? prev.filter(l => l !== opt.id) : [...prev, opt.id]);
                                                    }}
                                                    className={cn(
                                                        'w-full text-left px-3 py-2 rounded-xl transition-colors flex items-center justify-between group',
                                                        labels.includes(opt.id) ? 'bg-[#f45d48]/20 border border-[#f45d48]/30' : 'hover:bg-gray-700/50'
                                                    )}
                                                >
                                                    <div>
                                                        <div className={cn('text-[14px] font-bold', labels.includes(opt.id) ? 'text-[#f45d48]' : 'text-gray-800 dark:text-gray-200')}>
                                                            {opt.label}
                                                        </div>
                                                        <div className="text-[11px] text-gray-400">{opt.desc}</div>
                                                    </div>
                                                    {labels.includes(opt.id) && <FiCheck className="text-[#f45d48]" size={16} />}
                                                </button>
                                            ))}
                                            {labels.length > 0 && (
                                                <button
                                                    onClick={() => { setLabels([]); setIsLabelDropdownOpen(false); }}
                                                    className="w-full text-center py-2 text-[12px] text-gray-400 hover:text-white transition-colors"
                                                >
                                                    {t('common.clear_all', 'Clear all')}
                                                </button>
                                            )}
                                        </div>
                                    </div>
                                )}
                            </div>
                        </div>

                        <div className="flex items-center gap-3 pr-2">
                            {/* Language */}
                            <div className="relative">
                                <button onClick={() => setIsLanguageDropdownOpen(!isLanguageDropdownOpen)}
                                    className="text-[13px] font-bold text-[#1d9bf0] hover:text-[#60b8f5] transition-colors"
                                >{ALL_LANGUAGES.find(l => l.code === postLanguage)?.englishName || 'English'}</button>
                                {isLanguageDropdownOpen && (
                                    <div className="absolute bottom-full right-0 mb-2 w-52 bg-white dark:bg-[#1e2028] border border-gray-200 dark:border-gray-700 rounded-2xl shadow-2xl overflow-hidden z-[65]">
                                        <div className="max-h-[260px] overflow-y-auto p-1 space-y-0.5">
                                            {['en', 'vi', 'ja', 'fr', 'ko', 'zh'].map(code => {
                                                const lang = ALL_LANGUAGES.find(l => l.code === code);
                                                if (!lang) return null;
                                                return (
                                                    <button key={code} onClick={() => { setPostLanguage(code); setIsLanguageManual(true); setIsLanguageDropdownOpen(false); }}
                                                        className={cn('w-full text-left px-4 py-2.5 rounded-xl text-[14px] transition-colors', postLanguage === code ? 'bg-[#1d9bf0] text-white font-bold' : 'text-gray-700 dark:text-gray-200 hover:bg-gray-100 dark:hover:bg-gray-700/50')}
                                                    >{lang.englishName}</button>
                                                );
                                            })}
                                            <div className="h-px bg-gray-200 dark:bg-gray-700 my-1" />
                                            <button onClick={() => { setIsLanguageDropdownOpen(false); setIsLanguageModalOpen(true); }}
                                                className="w-full flex items-center justify-between px-4 py-2 text-[13px] text-gray-500 hover:bg-gray-100 dark:hover:bg-gray-700/50 rounded-xl transition-colors"
                                            >More languages… <FiChevronRight size={13} /></button>
                                        </div>
                                    </div>
                                )}
                            </div>
                            <span className={cn('text-[14px] font-medium tabular-nums', isOverLimit ? 'text-red-500 font-bold' : remainingChars <= 20 ? 'text-yellow-500' : 'text-gray-400')}>{remainingChars}</span>
                            <div className="w-[22px] h-[22px] flex-shrink-0">
                                <svg className="w-full h-full -rotate-90" viewBox="0 0 22 22">
                                    <circle cx="11" cy="11" r="9" fill="none" strokeWidth="2.5" className="stroke-gray-700/50" />
                                    <circle cx="11" cy="11" r="9" fill="none" strokeWidth="2.5"
                                        strokeDasharray={`${2 * Math.PI * 9}`}
                                        strokeDashoffset={`${2 * Math.PI * 9 * (1 - Math.min(content.length / POST_CHARACTER_LIMIT, 1))}`}
                                        strokeLinecap="round"
                                        className={cn('transition-all duration-150', isOverLimit ? 'stroke-red-500' : remainingChars <= 20 ? 'stroke-yellow-500' : 'stroke-[#1d9bf0]')}
                                    />
                                </svg>
                            </div>
                            {!isEditing && threadSegments.length < MAX_THREAD_SEGMENTS - 1 && (
                                <button
                                    type="button"
                                    aria-label={t('post.add_thread_post', 'Add post to thread')}
                                    title={t('post.add_thread_post', 'Add post to thread')}
                                    onClick={handleAddThreadSegment}
                                    disabled={isBusyPublishing}
                                    className="w-[24px] h-[24px] ml-1 rounded-full border border-[#1d9bf0] text-[#1d9bf0] hover:bg-[#1d9bf0]/10 flex items-center justify-center transition-colors disabled:opacity-40 cursor-pointer flex-shrink-0"
                                >
                                    <FiPlus size={14} strokeWidth={2.5} />
                                </button>
                            )}
                        </div>
                    </div>
                </div>
            </div>

            {/* Emoji Picker Overlay */}
            {showEmojiPicker && (
                <div className="fixed inset-0 z-[70] flex items-end justify-center sm:items-center p-4 bg-black/20" onClick={() => setShowEmojiPicker(false)}>
                    <div className="rounded-xl overflow-hidden shadow-2xl" onClick={e => e.stopPropagation()}>
                        <EmojiPicker onEmojiClick={(d) => { setContent(p => p + d.emoji); }} theme={Theme.DARK} width={320} height={420} lazyLoadEmojis />
                    </div>
                </div>
            )}

            {/* Alt Text Modal */}
            <AltTextModal
                isOpen={isAltModalOpen}
                onClose={() => setIsAltModalOpen(false)}
                imageUrl={(editingImageIndex !== null && images[editingImageIndex]) ? images[editingImageIndex].url : ''}
                initialAlt={(editingImageIndex !== null && images[editingImageIndex]) ? (images[editingImageIndex].alt || '') : ''}
                onSave={saveAltText}
            />

            <PostInteractionSettingsModal
                isOpen={isInteractionModalOpen}
                onClose={() => setIsInteractionModalOpen(false)}
                replyRestriction={replyRestriction}
                setReplyRestriction={setReplyRestriction}
                allowQuotes={allowQuotes}
                setAllowQuotes={setAllowQuotes}
            />

            <LanguagePickerModal
                isOpen={isLanguageModalOpen}
                onClose={() => setIsLanguageModalOpen(false)}
                selectedCode={postLanguage}
                onSelect={(code) => {
                    setPostLanguage(code);
                    setIsLanguageManual(true);
                }}
            />

            {/* GIF Picker Overlay */}
            {showGifPicker && (
                <div className="fixed inset-0 z-[60] flex items-center justify-center p-4 bg-black/20 backdrop-blur-sm lg:p-12">
                    <div className="bg-white dark:bg-dark-surface w-full max-w-lg h-[500px] rounded-2xl shadow-2xl overflow-hidden flex flex-col">
                        <GifPicker
                            onSelect={(url) => {
                                setSelectedGifUrl(url);
                                setImages([]);
                                setVideo(null);
                                setVideoFile(null);
                                setShowGifPicker(false);
                            }}
                            onClose={() => setShowGifPicker(false)}
                        />
                    </div>
                </div>
            )}

            {/* Drafts Picker Modal */}
            <DraftsModal
                isOpen={isDraftsOpen}
                onClose={() => setIsDraftsOpen(false)}
                onSelectDraft={handleSelectDraft}
            />

            {/* Discard / Save Draft Prompt */}
            {isEditing ? (
                <ConfirmModal
                    isOpen={showConfirm}
                    onClose={() => setShowConfirm(false)}
                    onConfirm={performClose}
                    title={t('post.discard_title')}
                    message={t('post.discard_message')}
                    confirmLabel={t('post.discard_confirm')}
                    cancelLabel={t('post.discard_cancel')}
                    variant="danger"
                />
            ) : (
                showConfirm && (
                    <div
                        className="fixed inset-0 z-[75] flex items-center justify-center p-4 bg-black/70 animate-in fade-in duration-150"
                        onClick={() => setShowConfirm(false)}
                    >
                        <div
                            role="dialog"
                            aria-modal="true"
                            aria-label={t('drafts.save_prompt_title', 'Save this post as a draft?')}
                            onClick={(e) => e.stopPropagation()}
                            className="w-full max-w-[380px] rounded-[20px] border border-[#c0cad8] dark:border-dark-border bg-white dark:bg-dark-bg p-6 shadow-2xl"
                        >
                            <h3 className="text-[19px] font-bold text-gray-900 dark:text-white leading-snug">
                                {t('drafts.save_prompt_title', 'Save this post as a draft?')}
                            </h3>
                            <p className="text-[14px] text-[#405168] dark:text-dark-text-secondary mt-2">
                                {t('drafts.save_prompt_desc', 'You can finish editing it later from your Drafts.')}
                            </p>
                            {(images.length > 0 || !!video || !!selectedGifUrl) && (
                                <p className="text-[12.5px] text-amber-600 dark:text-amber-400 bg-amber-50 dark:bg-amber-950/40 rounded-[10px] px-3 py-2 mt-3">
                                    {t('drafts.media_not_saved_note', "Attached images, videos, or GIFs aren't saved in drafts yet — only text, links, quote, language, and settings are kept.")}
                                </p>
                            )}
                            <div className="flex flex-col gap-2 mt-5">
                                <button
                                    type="button"
                                    onClick={() => { void handleSaveDraft(); }}
                                    disabled={isSavingDraft}
                                    className="w-full rounded-full py-2.5 px-5 bg-[#006AFF] hover:bg-[#0059d6] text-white font-semibold text-[15px] transition-colors disabled:opacity-60 cursor-pointer"
                                >
                                    {isSavingDraft ? t('common.saving', 'Saving…') : t('drafts.save_draft', 'Save draft')}
                                </button>
                                <button
                                    type="button"
                                    onClick={performClose}
                                    disabled={isSavingDraft}
                                    className="w-full rounded-full py-2.5 px-5 bg-red-50 dark:bg-red-900/20 hover:bg-red-100 dark:hover:bg-red-900/30 text-red-600 dark:text-red-400 font-semibold text-[15px] transition-colors cursor-pointer"
                                >
                                    {t('drafts.discard', 'Discard')}
                                </button>
                                <button
                                    type="button"
                                    onClick={() => setShowConfirm(false)}
                                    disabled={isSavingDraft}
                                    className="w-full rounded-full py-2 px-5 text-[#405168] dark:text-dark-text-secondary hover:bg-gray-100 dark:hover:bg-dark-surface font-medium text-[14.5px] transition-colors cursor-pointer"
                                >
                                    {t('drafts.keep_editing', 'Keep editing')}
                                </button>
                            </div>
                        </div>
                    </div>
                )
            )}
        </>
    );
};

export default CreatePostModal;
