import React, { useCallback, useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import {
    FiArrowLeft,
    FiShield,
    FiAlertTriangle,
    FiCheckCircle,
    FiFlag,
    FiInbox,
    FiClock,
    FiCheck,
    FiX,
    FiSend,
    FiRefreshCw,
} from 'react-icons/fi';
import { formatDistanceToNow } from 'date-fns';
import { useDocumentTitle } from '../hooks/useDocumentTitle';
import { useAppDispatch } from '../hooks/useAppDispatch';
import { showToast } from '../redux/slices/toastSlice';
import { moderationInboxService } from '../services/moderationInboxService';
import {
    ModerationInboxOverview,
    ModerationNotice,
    SubmittedReport,
} from '../types/moderationInbox';
import { cn } from '../utils/classNames';
import LoadingIndicator from '../components/common/LoadingIndicator';

type InboxTab = 'notices' | 'reports';

const ModerationInboxPage: React.FC = () => {
    const navigate = useNavigate();
    const dispatch = useAppDispatch();
    const { t } = useTranslation();
    useDocumentTitle(t('moderation.inbox_title', 'Moderation inbox'));

    const [activeTab, setActiveTab] = useState<InboxTab>('notices');
    const [overview, setOverview] = useState<ModerationInboxOverview | null>(null);
    const [loading, setLoading] = useState(true);
    const [appealNotice, setAppealNotice] = useState<ModerationNotice | null>(null);
    const [appealReason, setAppealReason] = useState('');
    const [submittingAppeal, setSubmittingAppeal] = useState(false);

    const loadOverview = useCallback(async () => {
        try {
            setLoading(true);
            const data = await moderationInboxService.getOverview();
            setOverview(data);
        } catch (error) {
            console.error('Failed to load moderation inbox:', error);
            dispatch(
                showToast({
                    message: t('moderation.inbox_load_error', 'Failed to load moderation inbox.'),
                    type: 'error',
                })
            );
        } finally {
            setLoading(false);
        }
    }, [dispatch, t]);

    useEffect(() => {
        loadOverview();
    }, [loadOverview]);

    const handleMarkRead = async (noticeId: string) => {
        try {
            await moderationInboxService.markNoticeRead(noticeId);
            setOverview((prev) =>
                prev
                    ? {
                          ...prev,
                          standing: {
                              ...prev.standing,
                              unreadCount: Math.max(0, prev.standing.unreadCount - 1),
                          },
                          notices: prev.notices.map((n) =>
                              n.id === noticeId ? { ...n, isRead: true } : n
                          ),
                      }
                    : prev
            );
        } catch {
            // Non-blocking
        }
    };

    const handleMarkAllRead = async () => {
        try {
            await moderationInboxService.markAllRead();
            setOverview((prev) =>
                prev
                    ? {
                          ...prev,
                          standing: { ...prev.standing, unreadCount: 0 },
                          notices: prev.notices.map((n) => ({ ...n, isRead: true })),
                      }
                    : prev
            );
            dispatch(
                showToast({
                    message: t('moderation.marked_all_read', 'All notices marked as read.'),
                    type: 'success',
                })
            );
        } catch {
            dispatch(
                showToast({
                    message: t('moderation.mark_read_error', 'Could not mark notices as read.'),
                    type: 'error',
                })
            );
        }
    };

    const handleSubmitAppeal = async () => {
        if (!appealNotice) return;
        const trimmed = appealReason.trim();
        if (!trimmed) {
            dispatch(
                showToast({
                    message: t('moderation.appeal_reason_required', 'Please explain why you are appealing.'),
                    type: 'error',
                })
            );
            return;
        }

        try {
            setSubmittingAppeal(true);
            const appeal = await moderationInboxService.submitAppeal(appealNotice.id, trimmed);
            setOverview((prev) =>
                prev
                    ? {
                          ...prev,
                          notices: prev.notices.map((n) =>
                              n.id === appealNotice.id
                                  ? { ...n, isRead: true, canAppeal: false, latestAppeal: appeal }
                                  : n
                          ),
                      }
                    : prev
            );
            setAppealNotice(null);
            setAppealReason('');
            dispatch(
                showToast({
                    message: t('moderation.appeal_submitted', 'Appeal submitted for review.'),
                    type: 'success',
                })
            );
        } catch (error: any) {
            const msg = error?.response?.data?.message || error?.message || 'Failed to submit appeal.';
            dispatch(showToast({ message: msg, type: 'error' }));
        } finally {
            setSubmittingAppeal(false);
        }
    };

    const standing = overview?.standing;

    const getStandingConfig = (level?: string) => {
        switch (level) {
            case 'suspended':
                return {
                    label: t('moderation.standing_suspended', 'Account Suspended'),
                    desc: t(
                        'moderation.standing_suspended_desc',
                        'Your account is currently suspended. Review notices below to submit an appeal.'
                    ),
                    bg: 'bg-red-50 dark:bg-red-900/20 border-red-200 dark:border-red-800/60',
                    badge: 'bg-red-600 text-white',
                    icon: <FiAlertTriangle size={22} className="text-red-600 dark:text-red-400" />,
                };
            case 'at_risk':
                return {
                    label: t('moderation.standing_at_risk', 'At Risk of Suspension'),
                    desc: t(
                        'moderation.standing_at_risk_desc',
                        'You have multiple active strikes. Additional violations may result in account suspension.'
                    ),
                    bg: 'bg-orange-50 dark:bg-orange-900/20 border-orange-200 dark:border-orange-800/60',
                    badge: 'bg-orange-600 text-white',
                    icon: <FiAlertTriangle size={22} className="text-orange-600 dark:text-orange-400" />,
                };
            case 'warning':
                return {
                    label: t('moderation.standing_warning', 'Active Warning / Strike'),
                    desc: t(
                        'moderation.standing_warning_desc',
                        'Your account has an active moderation notice or strike. Strikes expire automatically over time.'
                    ),
                    bg: 'bg-amber-50 dark:bg-amber-900/20 border-amber-200 dark:border-amber-800/60',
                    badge: 'bg-amber-600 text-white',
                    icon: <FiAlertTriangle size={22} className="text-amber-600 dark:text-amber-400" />,
                };
            default:
                return {
                    label: t('moderation.standing_good', 'Good Standing'),
                    desc: t(
                        'moderation.standing_good_desc',
                        'You have no active strikes or unresolved moderation actions against your account.'
                    ),
                    bg: 'bg-emerald-50 dark:bg-emerald-900/20 border-emerald-200 dark:border-emerald-800/60',
                    badge: 'bg-emerald-600 text-white',
                    icon: <FiCheckCircle size={22} className="text-emerald-600 dark:text-emerald-400" />,
                };
        }
    };

    const formatReasonType = (reasonType: string) => {
        const key = reasonType.split('#').pop() || reasonType;
        switch (key) {
            case 'reasonSpam':
                return t('moderation.reason_spam', 'Spam');
            case 'reasonViolation':
                return t('moderation.reason_violation', 'Violation');
            case 'reasonMisleading':
                return t('moderation.reason_misleading', 'Misleading');
            case 'reasonSexual':
                return t('moderation.reason_sexual', 'Sexual Content');
            case 'reasonRude':
                return t('moderation.reason_rude', 'Harassment / Rude');
            default:
                return t('moderation.reason_other', 'Other');
        }
    };

    const getReportStatusBadge = (status: string) => {
        switch (status.toLowerCase()) {
            case 'action_taken':
            case 'resolved':
                return (
                    <span className="inline-flex items-center gap-1 px-2.5 py-0.5 rounded-full text-xs font-semibold bg-emerald-100 text-emerald-700 dark:bg-emerald-900/30 dark:text-emerald-300">
                        <FiCheck size={12} />
                        {status === 'action_taken'
                            ? t('moderation.report_action_taken', 'Action Taken')
                            : t('moderation.report_resolved', 'Resolved')}
                    </span>
                );
            case 'dismissed':
                return (
                    <span className="inline-flex items-center gap-1 px-2.5 py-0.5 rounded-full text-xs font-semibold bg-gray-100 text-gray-600 dark:bg-dark-surface dark:text-dark-text-secondary">
                        <FiX size={12} />
                        {t('moderation.report_dismissed', 'No Action Needed')}
                    </span>
                );
            case 'under_review':
                return (
                    <span className="inline-flex items-center gap-1 px-2.5 py-0.5 rounded-full text-xs font-semibold bg-blue-100 text-blue-700 dark:bg-blue-900/30 dark:text-blue-300">
                        <FiClock size={12} />
                        {t('moderation.report_under_review', 'Under Review')}
                    </span>
                );
            default:
                return (
                    <span className="inline-flex items-center gap-1 px-2.5 py-0.5 rounded-full text-xs font-semibold bg-amber-100 text-amber-700 dark:bg-amber-900/30 dark:text-amber-300">
                        <FiClock size={12} />
                        {t('moderation.report_open', 'Submitted')}
                    </span>
                );
        }
    };

    const standingStyle = getStandingConfig(standing?.standingLevel);

    return (
        <div className="min-h-screen border-r border-gray-200 dark:border-dark-border bg-white dark:bg-dark-bg">
            {/* Header */}
            <div className="sticky top-0 z-20 bg-white/95 dark:bg-dark-bg/95 backdrop-blur-md border-b border-gray-200 dark:border-dark-border p-4 flex items-center justify-between">
                <div className="flex items-center gap-4">
                    <button
                        onClick={() => navigate(-1)}
                        className="p-2 hover:bg-gray-100 dark:hover:bg-dark-surface rounded-full transition-colors"
                    >
                        <FiArrowLeft size={20} className="dark:text-dark-text" />
                    </button>
                    <div>
                        <div className="flex items-center gap-2">
                            <h1 className="text-xl font-bold text-gray-900 dark:text-dark-text">
                                {t('moderation.inbox_title', 'Moderation inbox')}
                            </h1>
                            <span className="px-2 py-0.5 rounded-full text-[11px] font-bold uppercase tracking-wide bg-blue-100 text-blue-700 dark:bg-blue-900/40 dark:text-blue-300">
                                Beta
                            </span>
                        </div>
                        <p className="text-xs text-gray-500 dark:text-dark-text-secondary">
                            {t('moderation.inbox_subtitle', 'Account standing, notices, appeals, and report status')}
                        </p>
                    </div>
                </div>
                <button
                    onClick={loadOverview}
                    disabled={loading}
                    title={t('common.refresh', 'Refresh')}
                    className="p-2 rounded-full hover:bg-gray-100 dark:hover:bg-dark-surface text-gray-600 dark:text-dark-text-secondary transition-colors"
                >
                    <FiRefreshCw size={18} className={loading ? 'animate-spin' : ''} />
                </button>
            </div>

            {loading && !overview ? (
                <div className="py-20 flex justify-center">
                    <LoadingIndicator />
                </div>
            ) : (
                <div className="pb-20">
                    {/* Account Standing Card */}
                    <div className="p-4">
                        <div className={cn('p-4 rounded-2xl border transition-colors', standingStyle.bg)}>
                            <div className="flex items-start justify-between gap-3">
                                <div className="flex items-start gap-3">
                                    <div className="mt-0.5 shrink-0">{standingStyle.icon}</div>
                                    <div>
                                        <div className="flex flex-wrap items-center gap-2">
                                            <h2 className="font-bold text-[16px] text-gray-900 dark:text-dark-text">
                                                {standingStyle.label}
                                            </h2>
                                            {standing?.syncedWithBluesky && (
                                                <span className="px-2 py-0.5 rounded-full text-[11px] font-semibold bg-white/80 dark:bg-dark-bg/70 text-blue-600 dark:text-blue-300 border border-blue-200 dark:border-blue-800">
                                                    Bluesky Synced
                                                </span>
                                            )}
                                        </div>
                                        <p className="text-sm text-gray-700 dark:text-dark-text-secondary mt-1">
                                            {standingStyle.desc}
                                        </p>
                                    </div>
                                </div>
                            </div>

                            <div className="grid grid-cols-3 gap-2 mt-4 pt-3 border-t border-black/10 dark:border-white/10 text-center">
                                <div>
                                    <div className="text-lg font-bold text-gray-900 dark:text-dark-text">
                                        {standing?.activeStrikes ?? 0}
                                    </div>
                                    <div className="text-xs text-gray-600 dark:text-dark-text-secondary">
                                        {t('moderation.active_strikes', 'Active strikes')}
                                    </div>
                                </div>
                                <div>
                                    <div className="text-lg font-bold text-gray-900 dark:text-dark-text">
                                        {standing?.activeStrikePoints ?? 0}
                                    </div>
                                    <div className="text-xs text-gray-600 dark:text-dark-text-secondary">
                                        {t('moderation.strike_points', 'Strike points')}
                                    </div>
                                </div>
                                <div>
                                    <div className="text-lg font-bold text-gray-900 dark:text-dark-text">
                                        {overview?.submittedReports.length ?? 0}
                                    </div>
                                    <div className="text-xs text-gray-600 dark:text-dark-text-secondary">
                                        {t('moderation.reports_filed', 'Reports filed')}
                                    </div>
                                </div>
                            </div>

                            {standing?.nextStrikeExpiration && (
                                <div className="mt-3 text-xs text-gray-600 dark:text-dark-text-secondary flex items-center gap-1.5">
                                    <FiClock size={13} />
                                    <span>
                                        {t('moderation.next_strike_expires', 'Next strike expires')}{' '}
                                        {formatDistanceToNow(new Date(standing.nextStrikeExpiration), { addSuffix: true })}
                                    </span>
                                </div>
                            )}
                        </div>
                    </div>

                    {/* Tabs */}
                    <div className="flex border-b border-gray-200 dark:border-dark-border px-4">
                        <button
                            onClick={() => setActiveTab('notices')}
                            className={cn(
                                'flex items-center gap-2 py-3 px-4 text-sm font-bold border-b-2 transition-colors',
                                activeTab === 'notices'
                                    ? 'border-blue-500 text-blue-600 dark:text-blue-400'
                                    : 'border-transparent text-gray-500 hover:text-gray-800 dark:text-dark-text-secondary'
                            )}
                        >
                            <FiInbox size={16} />
                            <span>{t('moderation.notices_appeals_tab', 'Notices & Appeals')}</span>
                            {(standing?.unreadCount ?? 0) > 0 && (
                                <span className="px-1.5 py-0.5 text-[11px] rounded-full bg-blue-600 text-white">
                                    {standing?.unreadCount}
                                </span>
                            )}
                        </button>
                        <button
                            onClick={() => setActiveTab('reports')}
                            className={cn(
                                'flex items-center gap-2 py-3 px-4 text-sm font-bold border-b-2 transition-colors',
                                activeTab === 'reports'
                                    ? 'border-blue-500 text-blue-600 dark:text-blue-400'
                                    : 'border-transparent text-gray-500 hover:text-gray-800 dark:text-dark-text-secondary'
                            )}
                        >
                            <FiFlag size={16} />
                            <span>{t('moderation.submitted_reports_tab', 'My Reports')}</span>
                            {(overview?.submittedReports.length ?? 0) > 0 && (
                                <span className="px-1.5 py-0.5 text-[11px] rounded-full bg-gray-200 dark:bg-dark-surface text-gray-700 dark:text-dark-text">
                                    {overview?.submittedReports.length}
                                </span>
                            )}
                        </button>
                    </div>

                    {/* Tab Content */}
                    {activeTab === 'notices' ? (
                        <div className="divide-y divide-gray-100 dark:divide-dark-border/50">
                            {(standing?.unreadCount ?? 0) > 0 && (
                                <div className="px-4 py-2.5 bg-gray-50/70 dark:bg-dark-surface/30 flex justify-end">
                                    <button
                                        onClick={handleMarkAllRead}
                                        className="text-xs font-semibold text-blue-600 dark:text-blue-400 hover:underline"
                                    >
                                        {t('moderation.mark_all_read', 'Mark all as read')}
                                    </button>
                                </div>
                            )}

                            {!overview?.notices.length ? (
                                <div className="py-16 px-6 text-center">
                                    <div className="w-12 h-12 rounded-full bg-gray-100 dark:bg-dark-surface mx-auto mb-3 flex items-center justify-center text-gray-400">
                                        <FiShield size={24} />
                                    </div>
                                    <h3 className="font-bold text-gray-900 dark:text-dark-text mb-1">
                                        {t('moderation.no_notices_title', 'No moderation notices')}
                                    </h3>
                                    <p className="text-sm text-gray-500 dark:text-dark-text-secondary max-w-sm mx-auto">
                                        {t(
                                            'moderation.no_notices_desc',
                                            'Content labels, takedown notices, warnings, and strike updates will appear here.'
                                        )}
                                    </p>
                                </div>
                            ) : (
                                overview.notices.map((notice) => (
                                    <div
                                        key={notice.id}
                                        onClick={() => !notice.isRead && handleMarkRead(notice.id)}
                                        className={cn(
                                            'p-4 transition-colors',
                                            !notice.isRead ? 'bg-blue-50/40 dark:bg-blue-900/10' : 'hover:bg-gray-50/60 dark:hover:bg-dark-surface/20'
                                        )}
                                    >
                                        <div className="flex items-start justify-between gap-3">
                                            <div className="flex items-center gap-2 flex-wrap">
                                                {!notice.isRead && (
                                                    <span className="w-2 h-2 rounded-full bg-blue-500 shrink-0" />
                                                )}
                                                <span className="px-2 py-0.5 rounded-full text-[11px] font-bold uppercase bg-gray-100 dark:bg-dark-surface text-gray-700 dark:text-dark-text">
                                                    {notice.actionType}
                                                </span>
                                                {notice.strikePoints > 0 && (
                                                    <span className="px-2 py-0.5 rounded-full text-[11px] font-bold bg-amber-100 text-amber-800 dark:bg-amber-900/30 dark:text-amber-300">
                                                        {notice.strikePoints} {notice.strikePoints === 1 ? 'strike pt' : 'strike pts'}
                                                    </span>
                                                )}
                                                {notice.isResolved && (
                                                    <span className="px-2 py-0.5 rounded-full text-[11px] font-bold bg-emerald-100 text-emerald-700 dark:bg-emerald-900/30 dark:text-emerald-300">
                                                        {t('moderation.resolved', 'Resolved')}
                                                    </span>
                                                )}
                                                {notice.source === 'bluesky' && (
                                                    <span className="px-2 py-0.5 rounded-full text-[11px] font-semibold bg-blue-100 text-blue-700 dark:bg-blue-900/30 dark:text-blue-300">
                                                        Bluesky
                                                    </span>
                                                )}
                                            </div>
                                            <span className="text-xs text-gray-400 shrink-0">
                                                {formatDistanceToNow(new Date(notice.createdAt), { addSuffix: true })}
                                            </span>
                                        </div>

                                        <h3 className="font-bold text-gray-900 dark:text-dark-text text-[15px] mt-2">
                                            {notice.title}
                                        </h3>
                                        <p className="text-sm text-gray-600 dark:text-dark-text-secondary mt-1 whitespace-pre-wrap">
                                            {notice.message}
                                        </p>

                                        {notice.subjectUri && (
                                            <div className="mt-2 text-xs font-mono text-gray-500 dark:text-dark-text-secondary bg-gray-100 dark:bg-dark-surface px-2.5 py-1.5 rounded-lg truncate">
                                                {notice.subjectUri}
                                            </div>
                                        )}

                                        {notice.latestAppeal && (
                                            <div className="mt-3 p-3 rounded-xl bg-gray-50 dark:bg-dark-surface/50 border border-gray-200 dark:border-dark-border text-sm">
                                                <div className="flex items-center justify-between gap-2">
                                                    <span className="font-semibold text-gray-800 dark:text-dark-text">
                                                        {t('moderation.appeal_status', 'Appeal status')}:{' '}
                                                        <span className="uppercase">{notice.latestAppeal.status}</span>
                                                    </span>
                                                    <span className="text-xs text-gray-400">
                                                        {formatDistanceToNow(new Date(notice.latestAppeal.createdAt), { addSuffix: true })}
                                                    </span>
                                                </div>
                                                <p className="text-gray-600 dark:text-dark-text-secondary text-xs mt-1">
                                                    {notice.latestAppeal.reason}
                                                </p>
                                                {notice.latestAppeal.resolutionNote && (
                                                    <p className="text-xs text-blue-600 dark:text-blue-400 mt-1.5 font-medium">
                                                        {t('moderation.reviewer_note', 'Reviewer note')}: {notice.latestAppeal.resolutionNote}
                                                    </p>
                                                )}
                                            </div>
                                        )}

                                        {notice.canAppeal && (
                                            <div className="mt-3">
                                                <button
                                                    onClick={(e) => {
                                                        e.stopPropagation();
                                                        setAppealNotice(notice);
                                                        setAppealReason('');
                                                    }}
                                                    className="inline-flex items-center gap-1.5 px-3.5 py-1.5 rounded-full text-xs font-bold bg-[#eff2f6] dark:bg-dark-surface hover:bg-[#e4e7eb] dark:hover:bg-dark-hover text-[#405168] dark:text-dark-text transition-colors"
                                                >
                                                    <FiSend size={12} />
                                                    {t('moderation.appeal_decision', 'Appeal decision')}
                                                </button>
                                            </div>
                                        )}
                                    </div>
                                ))
                            )}
                        </div>
                    ) : (
                        <div className="divide-y divide-gray-100 dark:divide-dark-border/50">
                            {!overview?.submittedReports.length ? (
                                <div className="py-16 px-6 text-center">
                                    <div className="w-12 h-12 rounded-full bg-gray-100 dark:bg-dark-surface mx-auto mb-3 flex items-center justify-center text-gray-400">
                                        <FiFlag size={24} />
                                    </div>
                                    <h3 className="font-bold text-gray-900 dark:text-dark-text mb-1">
                                        {t('moderation.no_reports_title', 'No reports submitted')}
                                    </h3>
                                    <p className="text-sm text-gray-500 dark:text-dark-text-secondary max-w-sm mx-auto">
                                        {t(
                                            'moderation.no_reports_desc',
                                            'When you report a post, account, or conversation, you can track its review status here.'
                                        )}
                                    </p>
                                </div>
                            ) : (
                                overview.submittedReports.map((report: SubmittedReport) => (
                                    <div key={report.id} className="p-4 hover:bg-gray-50/50 dark:hover:bg-dark-surface/20">
                                        <div className="flex items-center justify-between gap-2 flex-wrap">
                                            <div className="flex items-center gap-2">
                                                {getReportStatusBadge(report.status)}
                                                <span className="text-xs font-semibold text-gray-700 dark:text-dark-text">
                                                    {formatReasonType(report.reasonType)}
                                                </span>
                                                {report.source === 'bluesky' && (
                                                    <span className="px-2 py-0.5 rounded-full text-[11px] font-semibold bg-blue-100 text-blue-700 dark:bg-blue-900/30 dark:text-blue-300">
                                                        Bluesky
                                                    </span>
                                                )}
                                            </div>
                                            <span className="text-xs text-gray-400">
                                                {formatDistanceToNow(new Date(report.createdAt), { addSuffix: true })}
                                            </span>
                                        </div>

                                        <div className="mt-2 text-xs font-mono text-gray-500 dark:text-dark-text-secondary bg-gray-100 dark:bg-dark-surface px-2.5 py-1.5 rounded-lg truncate">
                                            {report.subjectUri}
                                        </div>

                                        {report.reasonText && (
                                            <p className="text-sm text-gray-600 dark:text-dark-text-secondary mt-2">
                                                {report.reasonText}
                                            </p>
                                        )}

                                        {report.resolutionNote && (
                                            <div className="mt-2 p-2.5 rounded-lg bg-blue-50/60 dark:bg-blue-900/10 text-xs text-blue-800 dark:text-blue-200">
                                                <span className="font-bold">{t('moderation.outcome', 'Outcome')}:</span>{' '}
                                                {report.resolutionNote}
                                            </div>
                                        )}
                                    </div>
                                ))
                            )}
                        </div>
                    )}
                </div>
            )}

            {/* Appeal Modal */}
            {appealNotice && (
                <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/60 backdrop-blur-xs p-4">
                    <div className="bg-white dark:bg-dark-bg w-full max-w-md rounded-2xl border border-gray-200 dark:border-dark-border shadow-2xl p-5">
                        <div className="flex items-center justify-between mb-3">
                            <h3 className="text-lg font-bold text-gray-900 dark:text-dark-text">
                                {t('moderation.appeal_decision', 'Appeal decision')}
                            </h3>
                            <button
                                onClick={() => setAppealNotice(null)}
                                className="p-1.5 rounded-full hover:bg-gray-100 dark:hover:bg-dark-surface text-gray-500"
                            >
                                <FiX size={18} />
                            </button>
                        </div>

                        <p className="text-xs font-semibold text-gray-500 dark:text-dark-text-secondary mb-2">
                            {appealNotice.title}
                        </p>
                        <textarea
                            value={appealReason}
                            onChange={(e) => setAppealReason(e.target.value)}
                            maxLength={1000}
                            rows={4}
                            placeholder={t(
                                'moderation.appeal_placeholder',
                                'Explain why you believe this moderation decision should be reversed...'
                            )}
                            className="w-full p-3 rounded-xl bg-gray-50 dark:bg-dark-surface border border-gray-200 dark:border-dark-border text-sm text-gray-900 dark:text-dark-text outline-none focus:border-blue-500 resize-none"
                        />
                        <div className="flex items-center justify-between mt-3">
                            <span className="text-xs text-gray-400">{appealReason.length} / 1000</span>
                            <div className="flex items-center gap-2">
                                <button
                                    onClick={() => setAppealNotice(null)}
                                    className="px-4 py-2 rounded-full text-sm font-semibold text-gray-600 dark:text-dark-text-secondary hover:bg-gray-100 dark:hover:bg-dark-surface"
                                >
                                    {t('common.cancel', 'Cancel')}
                                </button>
                                <button
                                    onClick={handleSubmitAppeal}
                                    disabled={submittingAppeal || !appealReason.trim()}
                                    className="px-4 py-2 rounded-full text-sm font-bold bg-blue-600 hover:bg-blue-700 text-white disabled:opacity-50"
                                >
                                    {submittingAppeal
                                        ? t('common.submitting', 'Submitting...')
                                        : t('moderation.submit_appeal', 'Submit appeal')}
                                </button>
                            </div>
                        </div>
                    </div>
                </div>
            )}
        </div>
    );
};

export default ModerationInboxPage;

