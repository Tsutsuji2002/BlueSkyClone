import React, { useState, useEffect } from 'react';
import { createPortal } from 'react-dom';
import { useTranslation } from 'react-i18next';
import { useAppDispatch } from '../hooks/useAppDispatch';
import { useSetLiveStatusMutation, useClearLiveStatusMutation } from '../redux/api/authApi';
import { updateProfileLocal } from '../redux/slices/userSlice';
import { showToast } from '../redux/slices/toastSlice';
import { ActorStatus } from '../types';
import { isActorLive, getLiveDurationRemaining } from '../utils/actorStatus';
import { normalizeSafeHttpUrl } from '../utils/profileLinks';

interface GoLiveModalProps {
    isOpen: boolean;
    onClose: () => void;
    currentStatus?: ActorStatus;
}

const DURATION_OPTIONS = [
    { minutes: 30, label: '30m' },
    { minutes: 60, label: '1h' },
    { minutes: 120, label: '2h' },
    { minutes: 240, label: '4h' },
];

const CloseIcon: React.FC = () => (
    <svg fill="none" viewBox="0 0 24 24" width="16" height="16" style={{ pointerEvents: 'none' }}>
        <path
            fill="currentColor"
            fillRule="evenodd"
            clipRule="evenodd"
            d="M4.293 4.293a1 1 0 0 1 1.414 0L12 10.586l6.293-6.293a1 1 0 1 1 1.414 1.414L13.414 12l6.293 6.293a1 1 0 0 1-1.414 1.414L12 13.414l-6.293 6.293a1 1 0 0 1-1.414-1.414L10.586 12 4.293 5.707a1 1 0 0 1 0-1.414Z"
        />
    </svg>
);

const GoLiveModal: React.FC<GoLiveModalProps> = ({ isOpen, onClose, currentStatus }) => {
    const { t } = useTranslation();
    const dispatch = useAppDispatch();
    const [setLiveStatus, { isLoading: isSetting }] = useSetLiveStatusMutation();
    const [clearLiveStatus, { isLoading: isClearing }] = useClearLiveStatusMutation();

    const currentlyLive = isActorLive(currentStatus);

    const [url, setUrl] = useState('');
    const [title, setTitle] = useState('');
    const [durationMinutes, setDurationMinutes] = useState(60);

    useEffect(() => {
        if (!isOpen) return;
        setUrl(currentStatus?.uri || '');
        setTitle(currentStatus?.title || '');
        setDurationMinutes(currentStatus?.durationMinutes || 60);
    }, [isOpen, currentStatus]);

    useEffect(() => {
        if (!isOpen) return;
        const onKeyDown = (e: KeyboardEvent) => {
            if (e.key === 'Escape') onClose();
        };
        window.addEventListener('keydown', onKeyDown);
        return () => window.removeEventListener('keydown', onKeyDown);
    }, [isOpen, onClose]);

    if (!isOpen) return null;

    const safeUrl = normalizeSafeHttpUrl(url);
    const isAllowlistedHost = (() => {
        if (!safeUrl) return true;
        try {
            const host = new URL(safeUrl).hostname.toLowerCase();
            return host === 'twitch.tv' || host.endsWith('.twitch.tv');
        } catch {
            return true;
        }
    })();
    const remaining = currentlyLive ? getLiveDurationRemaining(currentStatus?.expiresAt) : null;
    const isBusy = isSetting || isClearing;

    const handleGoLive = async () => {
        if (!safeUrl || isBusy) return;
        try {
            const updatedUser = await setLiveStatus({
                url: safeUrl,
                durationMinutes,
                title: title.trim() || undefined,
            }).unwrap();

            dispatch(updateProfileLocal({
                ...updatedUser,
                status: updatedUser.status ?? undefined,
            }));
            dispatch(showToast({ message: t('live.started_toast', 'Live status is now active.'), type: 'success' }));
            onClose();
        } catch (error) {
            const msg =
                (error as { data?: { message?: string }; message?: string })?.data?.message ||
                (error as { message?: string })?.message ||
                t('live.error_toast', 'Failed to update live status.');
            dispatch(showToast({ message: msg, type: 'error' }));
        }
    };

    const handleEndLive = async () => {
        if (isBusy) return;
        try {
            const updatedUser = await clearLiveStatus().unwrap();
            dispatch(updateProfileLocal({
                ...updatedUser,
                status: undefined,
            }));
            dispatch(showToast({ message: t('live.ended_toast', 'Live status ended.'), type: 'success' }));
            onClose();
        } catch (error) {
            const msg =
                (error as { data?: { message?: string }; message?: string })?.data?.message ||
                (error as { message?: string })?.message ||
                t('live.error_toast', 'Failed to update live status.');
            dispatch(showToast({ message: msg, type: 'error' }));
        }
    };

    return createPortal(
        <div
            className="fixed inset-0 z-[70] flex items-center justify-center p-5 bg-black/70 animate-in fade-in duration-150"
            onClick={onClose}
        >
            <div
                role="dialog"
                aria-modal="true"
                aria-label={currentlyLive ? t('live.manage_live', 'Manage live status') : t('live.go_live', 'Go live')}
                tabIndex={-1}
                onClick={(e) => e.stopPropagation()}
                className="relative w-full max-w-[480px] rounded-[20px] border border-[#c0cad8] dark:border-dark-border bg-white dark:bg-dark-bg p-6 shadow-[0_0_30px_rgba(0,0,0,0.12)] animate-in fade-in zoom-in-95 duration-200"
            >
                <button
                    type="button"
                    aria-label={t('common.cancel', 'Close')}
                    onClick={onClose}
                    className="absolute top-5 right-5 w-[33px] h-[33px] rounded-full bg-[#eff2f6] dark:bg-dark-surface hover:bg-[#e4e7eb] dark:hover:bg-dark-hover text-[#405168] dark:text-dark-text flex items-center justify-center transition-colors cursor-pointer"
                >
                    <CloseIcon />
                </button>

                <div className="flex flex-col gap-5 mt-1">
                    <div className="flex flex-col gap-1.5 pr-10">
                        <div className="flex items-center gap-2">
                            <h3 className="text-[20.6px] leading-[24px] tracking-[0.25px] font-bold text-black dark:text-dark-text">
                                {currentlyLive ? t('live.manage_live', 'Manage live status') : t('live.go_live', 'Go live')}
                            </h3>
                            {currentlyLive && (
                                <span className="inline-flex items-center px-2 py-0.5 rounded-[4px] bg-[#E11D48] text-white text-[10px] font-bold uppercase tracking-wider">
                                    LIVE
                                </span>
                            )}
                        </div>
                        <p className="text-[14.5px] leading-[20px] text-[#405168] dark:text-dark-text-secondary">
                            {currentlyLive && remaining
                                ? t('live.active_remaining', { time: remaining, defaultValue: `Your LIVE badge is active (${remaining}).` })
                                : t('live.subtitle', 'Show a LIVE badge on your avatar and link visitors directly to your stream.')}
                        </p>
                    </div>

                    <div className="flex flex-col gap-4">
                        <div>
                            <label className="block text-[13.1px] leading-[17px] tracking-[0.25px] font-medium text-[#405168] dark:text-dark-text-secondary mb-2">
                                {t('live.stream_url', 'Stream URL')}
                            </label>
                            <input
                                type="url"
                                autoFocus
                                value={url}
                                onChange={(e) => setUrl(e.target.value)}
                                placeholder={t('live.stream_url_placeholder', 'https://twitch.tv/yourchannel')}
                                className="w-full px-4 py-[11px] bg-[#eff2f6] dark:bg-dark-surface rounded-[10px] border border-transparent focus:border-[#006aff] outline-none text-[15px] leading-[18px] text-black dark:text-dark-text placeholder:text-[#667b99] transition-colors"
                            />
                            {safeUrl && !isAllowlistedHost && (
                                <p className="text-[12px] text-amber-600 dark:text-amber-400 mt-1.5">
                                    {t('live.twitch_host_warning', 'Note: Bluesky only displays LIVE badges for allowlisted hosts like twitch.tv. Other URLs save to your record but may not appear on bsky.app.')}
                                </p>
                            )}
                        </div>

                        <div>
                            <label className="block text-[13.1px] leading-[17px] tracking-[0.25px] font-medium text-[#405168] dark:text-dark-text-secondary mb-2">
                                {t('live.stream_title', 'Title (optional)')}
                            </label>
                            <input
                                type="text"
                                maxLength={120}
                                value={title}
                                onChange={(e) => setTitle(e.target.value)}
                                placeholder={t('live.stream_title_placeholder', 'e.g. Late night coding stream')}
                                className="w-full px-4 py-[11px] bg-[#eff2f6] dark:bg-dark-surface rounded-[10px] border border-transparent focus:border-[#006aff] outline-none text-[15px] leading-[18px] text-black dark:text-dark-text placeholder:text-[#667b99] transition-colors"
                            />
                        </div>

                        <div>
                            <label className="block text-[13.1px] leading-[17px] tracking-[0.25px] font-medium text-[#405168] dark:text-dark-text-secondary mb-2">
                                {t('live.duration', 'Duration')}
                            </label>
                            <div className="flex flex-wrap gap-2">
                                {DURATION_OPTIONS.map((opt) => {
                                    const active = durationMinutes === opt.minutes;
                                    return (
                                        <button
                                            key={opt.minutes}
                                            type="button"
                                            onClick={() => setDurationMinutes(opt.minutes)}
                                            className={`px-4 py-2 rounded-full text-[13.5px] font-medium transition-colors cursor-pointer ${
                                                active
                                                    ? 'bg-[#E11D48] text-white'
                                                    : 'bg-[#eff2f6] dark:bg-dark-surface hover:bg-[#e4e7eb] dark:hover:bg-dark-hover text-[#232e3e] dark:text-dark-text'
                                            }`}
                                        >
                                            {opt.label}
                                        </button>
                                    );
                                })}
                            </div>
                        </div>
                    </div>

                    <div className="flex flex-col gap-2 pt-1">
                        <button
                            type="button"
                            onClick={() => { void handleGoLive(); }}
                            disabled={!safeUrl || isBusy}
                            className="w-full flex items-center justify-center rounded-full py-3 px-6 text-[15px] font-semibold text-white bg-[#E11D48] hover:bg-[#be123c] disabled:opacity-50 disabled:cursor-default transition-colors cursor-pointer"
                        >
                            {isSetting
                                ? t('common.saving', 'Saving...')
                                : currentlyLive
                                    ? t('live.update_live', 'Update live status')
                                    : t('live.go_live', 'Go live')}
                        </button>

                        {currentlyLive && (
                            <button
                                type="button"
                                onClick={() => { void handleEndLive(); }}
                                disabled={isBusy}
                                className="w-full flex items-center justify-center rounded-full py-2.5 px-6 text-[15px] font-medium text-red-500 hover:bg-red-50 dark:hover:bg-red-900/20 disabled:opacity-50 transition-colors cursor-pointer"
                            >
                                {isClearing ? t('common.loading', 'Ending...') : t('live.end_live', 'End live status')}
                            </button>
                        )}
                    </div>
                </div>
            </div>
        </div>,
        document.body
    );
};

export default GoLiveModal;
