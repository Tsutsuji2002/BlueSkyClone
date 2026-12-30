import React, { useEffect } from 'react';
import { createPortal } from 'react-dom';
import { useTranslation } from 'react-i18next';
import { FiX, FiEdit2 } from 'react-icons/fi';
import { useGetPostVersionsQuery } from '../redux/api/postApi';
import { formatPostDate } from '../utils/formatDate';
import RichText from '../components/common/RichText';

interface PostVersionsModalProps {
    isOpen: boolean;
    onClose: () => void;
    postUri?: string;
    postId?: string;
}

const PostVersionsModal: React.FC<PostVersionsModalProps> = ({
    isOpen,
    onClose,
    postUri,
    postId,
}) => {
    const { t, i18n } = useTranslation();

    const { data, isLoading, isError } = useGetPostVersionsQuery(
        { uri: postUri, postId },
        { skip: !isOpen || (!postUri && !postId) }
    );

    useEffect(() => {
        if (!isOpen) return;
        const onKeyDown = (e: KeyboardEvent) => {
            if (e.key === 'Escape') onClose();
        };
        document.addEventListener('keydown', onKeyDown);
        return () => document.removeEventListener('keydown', onKeyDown);
    }, [isOpen, onClose]);

    if (!isOpen) return null;

    const versions = data?.versions ?? [];

    return createPortal(
        <div
            className="fixed inset-0 z-[100] flex items-center justify-center p-4 bg-black/60 backdrop-blur-xs"
            onClick={(e) => {
                e.stopPropagation();
                onClose();
            }}
        >
            <div
                role="dialog"
                aria-modal="true"
                aria-label={t('post.edit_history_title', 'Edit history')}
                onClick={(e) => e.stopPropagation()}
                className="w-full max-w-[540px] max-h-[80vh] flex flex-col rounded-[20px] border border-[#DCE2EA] dark:border-dark-border bg-white dark:bg-dark-surface shadow-2xl overflow-hidden"
            >
                {/* Sticky Header */}
                <div className="flex items-center justify-between px-5 py-3.5 border-b border-[#DCE2EA] dark:border-dark-border">
                    <div className="flex items-center gap-2">
                        <FiEdit2 size={17} className="text-[#405168] dark:text-[#8798B0]" />
                        <h2 className="text-[17px] leading-[22px] font-semibold text-black dark:text-white">
                            {t('post.edit_history_title', 'Edit history')}
                        </h2>
                    </div>
                    <button
                        type="button"
                        aria-label={t('common.close', 'Close')}
                        onClick={onClose}
                        className="w-[33px] h-[33px] rounded-full bg-[#EFF2F6] dark:bg-dark-bg hover:bg-[#DCE2EA] dark:hover:bg-white/10 flex items-center justify-center text-[#405168] dark:text-[#8798B0] transition-colors cursor-pointer"
                    >
                        <FiX size={18} />
                    </button>
                </div>

                {/* Body */}
                <div className="overflow-y-auto px-5 py-4 space-y-3">
                    {isLoading ? (
                        <div className="flex justify-center py-10">
                            <div className="animate-spin rounded-full h-7 w-7 border-b-2 border-[#006AFF]" />
                        </div>
                    ) : isError || versions.length === 0 ? (
                        <div className="text-center py-10 text-[14px] text-[#405168] dark:text-[#8798B0]">
                            {t('post.no_edit_history', 'No edit history is available for this post.')}
                        </div>
                    ) : (
                        versions.map((ver, idx) => {
                            const isCurrent = ver.isCurrent || idx === 0;
                            const isOriginal = idx === versions.length - 1;
                            const formattedDate = ver.createdAt
                                ? new Date(ver.createdAt).toLocaleString(i18n.language, {
                                      month: 'short',
                                      day: 'numeric',
                                      year: 'numeric',
                                      hour: 'numeric',
                                      minute: '2-digit',
                                  })
                                : '';

                            return (
                                <div
                                    key={`${ver.versionNumber}-${ver.cid || idx}`}
                                    className="rounded-[14px] border border-[#DCE2EA] dark:border-dark-border bg-[#F9FAFB] dark:bg-dark-bg p-4"
                                >
                                    <div className="flex items-center justify-between gap-2 mb-2">
                                        <span
                                            className={
                                                isCurrent
                                                    ? 'inline-flex items-center px-2 py-0.5 rounded-full text-[11px] font-semibold bg-[#E5F0FF] text-[#006AFF] dark:bg-blue-900/40 dark:text-blue-300'
                                                    : 'inline-flex items-center px-2 py-0.5 rounded-full text-[11px] font-semibold bg-[#EFF2F6] text-[#405168] dark:bg-dark-surface dark:text-[#8798B0]'
                                            }
                                        >
                                            {isCurrent
                                                ? t('post.version_current', 'Current')
                                                : isOriginal
                                                  ? t('post.version_original', 'Original')
                                                  : `v${ver.versionNumber}`}
                                        </span>
                                        {formattedDate && (
                                            <span
                                                className="text-[12px] text-[#405168] dark:text-[#8798B0]"
                                                title={ver.createdAt ? formatPostDate(ver.createdAt, i18n.language) : ''}
                                            >
                                                {formattedDate}
                                            </span>
                                        )}
                                    </div>

                                    {ver.content ? (
                                        <RichText
                                            content={ver.content}
                                            facets={ver.facets}
                                            className="text-[15px] leading-[21px] text-gray-900 dark:text-white whitespace-pre-wrap break-words"
                                        />
                                    ) : (
                                        <p className="text-[14px] italic text-[#667B99]">
                                            {t('post.empty_text', '(No text)')}
                                        </p>
                                    )}

                                    {ver.altTexts && ver.altTexts.some((a) => a && a.trim().length > 0) && (
                                        <div className="mt-3 pt-2.5 border-t border-[#DCE2EA] dark:border-dark-border space-y-1.5">
                                            <div className="text-[11px] font-semibold uppercase tracking-wide text-[#405168] dark:text-[#8798B0]">
                                                ALT
                                            </div>
                                            {ver.altTexts.map((alt, i) => (
                                                <p
                                                    key={i}
                                                    className="text-[12.5px] leading-[17px] text-[#405168] dark:text-[#8798B0]"
                                                >
                                                    {ver.altTexts!.length > 1 ? `#${i + 1}: ` : ''}
                                                    {alt || '—'}
                                                </p>
                                            ))}
                                        </div>
                                    )}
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

export default PostVersionsModal;
