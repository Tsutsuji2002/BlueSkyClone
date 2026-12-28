import React, { useEffect } from 'react';
import { createPortal } from 'react-dom';
import { useTranslation } from 'react-i18next';
import { FiTrash2, FiFileText, FiLink, FiMessageSquare, FiAlertTriangle } from 'react-icons/fi';
import { formatDistanceToNow } from 'date-fns';
import { useGetDraftsQuery, useDeleteDraftMutation } from '../redux/api/draftsApi';
import { useAppDispatch } from '../hooks/useAppDispatch';
import { showToast } from '../redux/slices/toastSlice';
import { PostDraft } from '../types';

interface DraftsModalProps {
    isOpen: boolean;
    onClose: () => void;
    onSelectDraft: (draft: PostDraft) => void;
}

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

const DraftsModal: React.FC<DraftsModalProps> = ({ isOpen, onClose, onSelectDraft }) => {
    const { t } = useTranslation();
    const dispatch = useAppDispatch();
    const { data, isLoading, isError, refetch } = useGetDraftsQuery({ limit: 50 }, { skip: !isOpen });
    const [deleteDraft, { isLoading: isDeleting }] = useDeleteDraftMutation();

    const drafts = data?.drafts ?? [];

    useEffect(() => {
        if (!isOpen) return;
        const onKeyDown = (e: KeyboardEvent) => {
            if (e.key === 'Escape') onClose();
        };
        window.addEventListener('keydown', onKeyDown);
        return () => window.removeEventListener('keydown', onKeyDown);
    }, [isOpen, onClose]);

    if (!isOpen) return null;

    const handleDelete = async (e: React.MouseEvent, id: string) => {
        e.stopPropagation();
        if (isDeleting) return;
        try {
            await deleteDraft(id).unwrap();
            dispatch(showToast({ message: t('drafts.deleted_toast', 'Draft deleted.'), type: 'success' }));
        } catch (error) {
            const msg =
                (error as { data?: { message?: string }; message?: string })?.data?.message ||
                t('drafts.delete_error', 'Failed to delete draft.');
            dispatch(showToast({ message: msg, type: 'error' }));
        }
    };

    const formatUpdated = (iso: string) => {
        if (!iso) return '';
        const date = new Date(iso);
        if (Number.isNaN(date.getTime())) return '';
        try {
            return formatDistanceToNow(date, { addSuffix: true });
        } catch {
            return '';
        }
    };

    return createPortal(
        <div
            className="fixed inset-0 z-[70] flex items-center justify-center p-4 bg-black/70 animate-in fade-in duration-150"
            onClick={onClose}
        >
            <div
                role="dialog"
                aria-modal="true"
                aria-label={t('drafts.title', 'Drafts')}
                onClick={(e) => e.stopPropagation()}
                className="relative w-full max-w-[540px] max-h-[82vh] flex flex-col rounded-[20px] border border-[#c0cad8] dark:border-dark-border bg-white dark:bg-dark-bg shadow-2xl overflow-hidden animate-in fade-in zoom-in-95 duration-200"
            >
                {/* Header */}
                <div className="flex items-center justify-between px-5 py-3.5 border-b border-[#DCE2EA] dark:border-dark-border flex-shrink-0">
                    <div className="flex items-center gap-2">
                        <h3 className="text-[18px] leading-[22px] font-bold text-black dark:text-dark-text">
                            {t('drafts.title', 'Drafts')}
                        </h3>
                        {drafts.length > 0 && (
                            <span className="text-[12px] font-semibold px-2 py-0.5 rounded-full bg-[#eff2f6] dark:bg-dark-surface text-[#405168] dark:text-dark-text-secondary">
                                {drafts.length}
                            </span>
                        )}
                    </div>
                    <button
                        type="button"
                        aria-label={t('common.close', 'Close')}
                        onClick={onClose}
                        className="w-[33px] h-[33px] rounded-full bg-[#eff2f6] dark:bg-dark-surface hover:bg-[#e4e7eb] dark:hover:bg-dark-hover text-[#405168] dark:text-dark-text flex items-center justify-center transition-colors cursor-pointer"
                    >
                        <CloseIcon />
                    </button>
                </div>

                {/* Body */}
                <div className="flex-1 overflow-y-auto divide-y divide-[#eef1f5] dark:divide-dark-border">
                    {isLoading ? (
                        <div className="p-10 flex items-center justify-center">
                            <div className="w-7 h-7 rounded-full border-3 border-[#006AFF] border-t-transparent animate-spin" />
                        </div>
                    ) : isError ? (
                        <div className="p-8 text-center">
                            <p className="text-[14px] text-red-500 mb-3">
                                {t('drafts.load_error', 'Could not load drafts from Bluesky.')}
                            </p>
                            <button
                                type="button"
                                onClick={() => { void refetch(); }}
                                className="px-4 py-2 rounded-full bg-[#eff2f6] dark:bg-dark-surface text-[13.5px] font-semibold text-[#232e3e] dark:text-dark-text hover:bg-[#e4e7eb] cursor-pointer"
                            >
                                {t('common.retry', 'Retry')}
                            </button>
                        </div>
                    ) : drafts.length === 0 ? (
                        <div className="p-10 text-center flex flex-col items-center gap-2">
                            <div className="w-12 h-12 rounded-full bg-[#eff2f6] dark:bg-dark-surface flex items-center justify-center text-[#667b99]">
                                <FiFileText size={22} />
                            </div>
                            <h4 className="text-[16px] font-semibold text-gray-900 dark:text-white mt-1">
                                {t('drafts.empty_title', 'No drafts yet')}
                            </h4>
                            <p className="text-[13.5px] text-[#405168] dark:text-dark-text-secondary max-w-[300px]">
                                {t('drafts.empty_desc', 'When you save a post for later, it will appear here synced across Bluesky.')}
                            </p>
                        </div>
                    ) : (
                        drafts.map((draft) => {
                            const firstPost = draft.posts?.[0];
                            const previewText = firstPost?.text?.trim() || '';
                            const hasLink = !!firstPost?.externalUrl;
                            const hasQuote = !!firstPost?.quoteUri;
                            const hasLabels = (firstPost?.labels?.length ?? 0) > 0;
                            const restricted = firstPost?.replyRestriction && firstPost.replyRestriction !== 'anyone';

                            return (
                                <div
                                    key={draft.id}
                                    role="button"
                                    tabIndex={0}
                                    onClick={() => onSelectDraft(draft)}
                                    onKeyDown={(e) => {
                                        if (e.key === 'Enter' || e.key === ' ') {
                                            e.preventDefault();
                                            onSelectDraft(draft);
                                        }
                                    }}
                                    className="px-5 py-4 flex items-start gap-3 hover:bg-[#f9fafb] dark:hover:bg-dark-surface/60 transition-colors cursor-pointer group"
                                >
                                    <div className="flex-1 min-w-0">
                                        <p className="text-[15px] leading-[20px] text-gray-900 dark:text-dark-text whitespace-pre-wrap break-words line-clamp-3">
                                            {previewText || (hasLink ? firstPost?.externalUrl : hasQuote ? t('drafts.quoted_post', 'Quoted post') : t('drafts.untitled', 'Untitled draft'))}
                                        </p>

                                        <div className="flex flex-wrap items-center gap-2 mt-2 text-[12px] text-[#667b99] dark:text-dark-text-secondary">
                                            <span>{formatUpdated(draft.updatedAt || draft.createdAt)}</span>
                                            {firstPost?.langs && firstPost.langs.length > 0 && (
                                                <span className="px-1.5 py-0.5 rounded bg-[#eff2f6] dark:bg-dark-surface uppercase font-medium">
                                                    {firstPost.langs[0]}
                                                </span>
                                            )}
                                            {hasLink && (
                                                <span className="inline-flex items-center gap-1 px-1.5 py-0.5 rounded bg-[#eff2f6] dark:bg-dark-surface">
                                                    <FiLink size={11} />
                                                    Link
                                                </span>
                                            )}
                                            {hasQuote && (
                                                <span className="inline-flex items-center gap-1 px-1.5 py-0.5 rounded bg-[#eff2f6] dark:bg-dark-surface">
                                                    <FiMessageSquare size={11} />
                                                    Quote
                                                </span>
                                            )}
                                            {hasLabels && (
                                                <span className="inline-flex items-center gap-1 px-1.5 py-0.5 rounded bg-amber-100 dark:bg-amber-900/40 text-amber-700 dark:text-amber-300">
                                                    <FiAlertTriangle size={11} />
                                                    CW
                                                </span>
                                            )}
                                            {restricted && (
                                                <span className="px-1.5 py-0.5 rounded bg-[#eff2f6] dark:bg-dark-surface capitalize">
                                                    {firstPost?.replyRestriction}
                                                </span>
                                            )}
                                        </div>
                                    </div>

                                    <button
                                        type="button"
                                        aria-label={t('drafts.delete', 'Delete draft')}
                                        onClick={(e) => { void handleDelete(e, draft.id); }}
                                        disabled={isDeleting}
                                        className="p-2 rounded-full text-[#667b99] hover:text-red-500 hover:bg-red-50 dark:hover:bg-red-900/20 transition-colors flex-shrink-0 cursor-pointer"
                                    >
                                        <FiTrash2 size={16} />
                                    </button>
                                </div>
                            );
                        })
                    )}
                </div>
            </div>
        </div>,
        document.body
    );
};

export default DraftsModal;
