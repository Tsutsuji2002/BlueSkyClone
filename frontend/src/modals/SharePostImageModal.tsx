import React, { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { FiCopy, FiDownload, FiMoon, FiShare2, FiSun, FiX } from 'react-icons/fi';
import { useAppDispatch } from '../hooks/useAppDispatch';
import { useAppSelector } from '../hooks/useAppSelector';
import { closeSharePostImage } from '../redux/slices/modalsSlice';
import { showToast } from '../redux/slices/toastSlice';
import { RootState } from '../redux/store';
import { cn } from '../utils/classNames';
import {
    canvasToPngBlob,
    renderPostToCanvas,
    ShareImageLayout,
    ShareImageTheme,
} from '../utils/sharePostImage';

const SharePostImageModal: React.FC = () => {
    const dispatch = useAppDispatch();
    const { t } = useTranslation();
    const { isOpen, post } = useAppSelector((state: RootState) => state.modals.sharePostImage);
    const themeMode = useAppSelector((state: RootState) => state.theme.colorMode);

    const [theme, setTheme] = useState<ShareImageTheme>('day');
    const [layout, setLayout] = useState<ShareImageLayout>('card');
    const [isRendering, setIsRendering] = useState(false);
    const [isBusy, setIsBusy] = useState(false);
    const [canNativeShare, setCanNativeShare] = useState(false);

    const previewCanvasRef = useRef<HTMLCanvasElement | null>(null);
    const renderVersionRef = useRef(0);

    // Sync initial sky theme with current app theme when opening
    useEffect(() => {
        if (isOpen) {
            const prefersDark =
                themeMode === 'dark' ||
                (themeMode === 'system' &&
                    typeof window !== 'undefined' &&
                    window.matchMedia?.('(prefers-color-scheme: dark)').matches);
            setTheme(prefersDark ? 'night' : 'day');
            setLayout('card');
        }
    }, [isOpen, themeMode]);

    // Detect Web Share API Level 2 file sharing support
    useEffect(() => {
        try {
            if (typeof navigator !== 'undefined' && typeof navigator.canShare === 'function') {
                const probe = new File([''], 'probe.png', { type: 'image/png' });
                setCanNativeShare(navigator.canShare({ files: [probe] }));
            } else {
                setCanNativeShare(false);
            }
        } catch {
            setCanNativeShare(false);
        }
    }, []);

    // Render post into the visible preview canvas whenever modal opens or theme switches
    useEffect(() => {
        if (!isOpen || !post) return;
        const version = ++renderVersionRef.current;
        setIsRendering(true);

        renderPostToCanvas(post, theme, layout)
            .then((rendered) => {
                if (renderVersionRef.current !== version) return;
                const target = previewCanvasRef.current;
                if (target) {
                    target.width = rendered.width;
                    target.height = rendered.height;
                    const ctx = target.getContext('2d');
                    if (ctx) {
                        ctx.clearRect(0, 0, target.width, target.height);
                        ctx.drawImage(rendered, 0, 0);
                    }
                }
            })
            .catch((err) => {
                console.error('[SharePostImageModal] Failed to render post image:', err);
                dispatch(showToast({ message: t('share_image.copy_failed', 'Failed to generate image'), type: 'error' }));
            })
            .finally(() => {
                if (renderVersionRef.current === version) {
                    setIsRendering(false);
                }
            });
    }, [isOpen, post, theme, layout, dispatch, t]);

    if (!isOpen || !post) return null;

    const getFilename = () => {
        const safeHandle = (post.author?.handle || 'post').replace(/[^a-zA-Z0-9._-]/g, '_');
        const rkey = (post.tid || post.uri?.split('/').pop() || post.id || 'share').replace(/[^a-zA-Z0-9_-]/g, '');
        return `bsky-${safeHandle}-${rkey}.png`;
    };

    const handleClose = () => {
        dispatch(closeSharePostImage());
    };

    const handleDownload = async () => {
        if (!previewCanvasRef.current || isRendering || isBusy) return;
        setIsBusy(true);
        try {
            const blob = await canvasToPngBlob(previewCanvasRef.current);
            const url = URL.createObjectURL(blob);
            const link = document.createElement('a');
            link.href = url;
            link.download = getFilename();
            document.body.appendChild(link);
            link.click();
            document.body.removeChild(link);
            window.setTimeout(() => URL.revokeObjectURL(url), 1000);
            dispatch(showToast({ message: t('share_image.downloaded', 'Image downloaded'), type: 'success' }));
        } catch (err) {
            console.error('[SharePostImageModal] Download failed:', err);
            dispatch(showToast({ message: t('share_image.copy_failed', 'Failed to export image'), type: 'error' }));
        } finally {
            setIsBusy(false);
        }
    };

    const handleCopy = async () => {
        if (!previewCanvasRef.current || isRendering || isBusy) return;
        setIsBusy(true);
        try {
            const blob = await canvasToPngBlob(previewCanvasRef.current);
            if (typeof navigator !== 'undefined' && navigator.clipboard && typeof (window as any).ClipboardItem === 'function') {
                const ClipboardItemCtor = (window as any).ClipboardItem;
                await navigator.clipboard.write([new ClipboardItemCtor({ 'image/png': blob })]);
                dispatch(showToast({ message: t('share_image.copied', 'Image copied to clipboard'), type: 'success' }));
            } else {
                await handleDownload();
            }
        } catch (err) {
            console.error('[SharePostImageModal] Copy failed:', err);
            dispatch(showToast({ message: t('share_image.copy_failed', 'Could not copy image to clipboard'), type: 'error' }));
        } finally {
            setIsBusy(false);
        }
    };

    const handleNativeShare = async () => {
        if (!previewCanvasRef.current || isRendering || isBusy) return;
        setIsBusy(true);
        try {
            const blob = await canvasToPngBlob(previewCanvasRef.current);
            const file = new File([blob], getFilename(), { type: 'image/png' });
            await navigator.share({
                files: [file],
                title: post.author?.displayName || post.author?.handle || 'Bluesky post',
            });
        } catch (err: any) {
            if (err?.name !== 'AbortError') {
                console.error('[SharePostImageModal] Native share failed:', err);
                dispatch(showToast({ message: t('share_image.copy_failed', 'Failed to share image'), type: 'error' }));
            }
        } finally {
            setIsBusy(false);
        }
    };

    return (
        <div
            className="fixed inset-0 z-[210] flex items-end sm:items-center justify-center sm:p-4 bg-black/60 backdrop-blur-sm"
            onClick={handleClose}
        >
            <div
                role="dialog"
                aria-modal="true"
                aria-label={t('share_image.title', 'Share as image')}
                className="bg-white dark:bg-dark-surface rounded-t-2xl sm:rounded-2xl w-full sm:max-w-[540px] max-h-[92vh] overflow-hidden shadow-2xl flex flex-col border border-[#DCE2EA] dark:border-dark-border"
                onClick={(e) => e.stopPropagation()}
            >
                {/* Header */}
                <div className="flex items-center justify-between px-5 py-3.5 border-b border-[#DCE2EA] dark:border-dark-border">
                    <h2 className="text-[18px] font-bold text-gray-900 dark:text-dark-text">
                        {t('share_image.title', 'Share as image')}
                    </h2>
                    <button
                        type="button"
                        aria-label="Close"
                        onClick={handleClose}
                        className="p-1.5 -mr-1.5 hover:bg-gray-100 dark:hover:bg-dark-bg rounded-full transition-colors"
                    >
                        <FiX size={20} className="text-[#526580] dark:text-dark-text-secondary" />
                    </button>
                </div>

                {/* Layout & theme selectors */}
                <div className="px-5 pt-4 flex flex-wrap items-center justify-center gap-2.5">
                    <div className="inline-flex items-center p-1 rounded-full bg-[#EFF2F6] dark:bg-dark-bg border border-[#DCE2EA] dark:border-dark-border">
                        <button
                            type="button"
                            onClick={() => setLayout('card')}
                            aria-pressed={layout === 'card'}
                            className={cn(
                                'px-3.5 py-1.5 rounded-full text-[13.5px] font-semibold transition-all',
                                layout === 'card'
                                    ? 'bg-white dark:bg-[#1E293B] text-[#0F172A] dark:text-white shadow-sm'
                                    : 'text-[#405168] dark:text-dark-text-secondary hover:text-gray-900 dark:hover:text-white'
                            )}
                        >
                            {t('share_image.card', 'Card')}
                        </button>
                        <button
                            type="button"
                            onClick={() => setLayout('story')}
                            aria-pressed={layout === 'story'}
                            className={cn(
                                'px-3.5 py-1.5 rounded-full text-[13.5px] font-semibold transition-all',
                                layout === 'story'
                                    ? 'bg-white dark:bg-[#1E293B] text-[#0F172A] dark:text-white shadow-sm'
                                    : 'text-[#405168] dark:text-dark-text-secondary hover:text-gray-900 dark:hover:text-white'
                            )}
                        >
                            {t('share_image.story', 'Story')}
                        </button>
                    </div>

                    <div className="inline-flex items-center p-1 rounded-full bg-[#EFF2F6] dark:bg-dark-bg border border-[#DCE2EA] dark:border-dark-border">
                        <button
                            type="button"
                            onClick={() => setTheme('day')}
                            aria-pressed={theme === 'day'}
                            className={cn(
                                'flex items-center gap-1.5 px-3.5 py-1.5 rounded-full text-[13.5px] font-semibold transition-all',
                                theme === 'day'
                                    ? 'bg-white text-[#006AFF] shadow-sm'
                                    : 'text-[#405168] dark:text-dark-text-secondary hover:text-gray-900 dark:hover:text-white'
                            )}
                        >
                            <FiSun size={15} />
                            {t('share_image.day', 'Day')}
                        </button>
                        <button
                            type="button"
                            onClick={() => setTheme('night')}
                            aria-pressed={theme === 'night'}
                            className={cn(
                                'flex items-center gap-1.5 px-3.5 py-1.5 rounded-full text-[13.5px] font-semibold transition-all',
                                theme === 'night'
                                    ? 'bg-[#1E293B] text-[#38BDF8] shadow-sm'
                                    : 'text-[#405168] dark:text-dark-text-secondary hover:text-gray-900 dark:hover:text-white'
                            )}
                        >
                            <FiMoon size={15} />
                            {t('share_image.night', 'Night')}
                        </button>
                    </div>
                </div>

                {/* Preview area */}
                <div className="flex-1 overflow-y-auto px-5 py-4 flex items-center justify-center">
                    <div
                        className={cn(
                            'relative w-full rounded-[18px] overflow-hidden shadow-md bg-[#EFF2F6] dark:bg-dark-bg min-h-[200px] flex items-center justify-center transition-all',
                            layout === 'story' ? 'max-w-[290px]' : 'max-w-[460px]'
                        )}
                    >
                        <canvas
                            ref={previewCanvasRef}
                            className={cn(
                                'w-full h-auto block transition-opacity duration-150',
                                isRendering ? 'opacity-40' : 'opacity-100'
                            )}
                        />
                        {isRendering && (
                            <div className="absolute inset-0 flex flex-col items-center justify-center gap-2 pointer-events-none">
                                <div className="w-7 h-7 border-3 border-[#006AFF] border-t-transparent rounded-full animate-spin" />
                                <span className="text-[12.5px] font-medium text-white bg-black/50 px-3 py-1 rounded-full">
                                    {t('share_image.rendering', 'Rendering preview...')}
                                </span>
                            </div>
                        )}
                    </div>
                </div>

                {/* Action buttons */}
                <div className="px-5 py-4 border-t border-[#DCE2EA] dark:border-dark-border flex items-center gap-2.5 bg-white dark:bg-dark-surface">
                    <button
                        type="button"
                        onClick={handleCopy}
                        disabled={isRendering || isBusy}
                        className="flex-1 flex items-center justify-center gap-2 py-2.5 px-4 rounded-full bg-[#EFF2F6] hover:bg-[#E2E8F0] dark:bg-dark-bg dark:hover:bg-dark-border text-[#0F172A] dark:text-white text-[14px] font-semibold transition-colors disabled:opacity-50"
                    >
                        <FiCopy size={16} />
                        {t('share_image.copy', 'Copy image')}
                    </button>
                    <button
                        type="button"
                        onClick={handleDownload}
                        disabled={isRendering || isBusy}
                        className="flex-1 flex items-center justify-center gap-2 py-2.5 px-4 rounded-full bg-[#006AFF] hover:bg-[#005CE0] text-white text-[14px] font-semibold transition-colors disabled:opacity-50"
                    >
                        <FiDownload size={16} />
                        {t('share_image.download', 'Download')}
                    </button>
                    {canNativeShare && (
                        <button
                            type="button"
                            onClick={handleNativeShare}
                            disabled={isRendering || isBusy}
                            aria-label={t('share_image.share', 'Share')}
                            className="flex items-center justify-center gap-2 py-2.5 px-4 rounded-full bg-[#EFF2F6] hover:bg-[#E2E8F0] dark:bg-dark-bg dark:hover:bg-dark-border text-[#0F172A] dark:text-white text-[14px] font-semibold transition-colors disabled:opacity-50"
                        >
                            <FiShare2 size={16} />
                        </button>
                    )}
                </div>
            </div>
        </div>
    );
};

export default SharePostImageModal;
