import React, { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useAppDispatch } from '../hooks/useAppDispatch';
import { useAppSelector } from '../hooks/useAppSelector';
import { updateSettings } from '../redux/slices/authSlice';
import { useUpdateSettingsMutation } from '../redux/api/authApi';
import { RootState } from '../redux/store';
import { useDocumentTitle } from '../hooks/useDocumentTitle';
import { showToast } from '../redux/slices/toastSlice';
import { cn } from '../utils/classNames';

const BETA_FEATURES_STORAGE_KEY = 'betaFeaturesEnabled';

const BetaFeaturesPage: React.FC = () => {
    const navigate = useNavigate();
    const dispatch = useAppDispatch();
    const { t } = useTranslation();
    const settings = useAppSelector((state: RootState) => state.auth.settings);
    const [updateSettingsMutation] = useUpdateSettingsMutation();

    const [betaEnabled, setBetaEnabled] = useState<boolean>(() => {
        const stored = localStorage.getItem(BETA_FEATURES_STORAGE_KEY);
        if (stored !== null) return stored === 'true';
        return false;
    });

    useDocumentTitle(t('settings.beta_features', 'Beta features'));

    const handleToggleBeta = () => {
        const next = !betaEnabled;
        setBetaEnabled(next);
        localStorage.setItem(BETA_FEATURES_STORAGE_KEY, next ? 'true' : 'false');
        // Sync private post view counts preference with the beta opt-in toggle
        if (settings?.enablePostViewCounts !== next) {
            dispatch(updateSettings({ enablePostViewCounts: next }));
            updateSettingsMutation({ enablePostViewCounts: next });
        }
    };

    const handleShareFeedback = () => {
        if (!betaEnabled) return;
        dispatch(
            showToast({
                message: t(
                    'beta_features.feedback_toast',
                    'Thanks for testing beta features! You can send feedback from Help & support.'
                ),
                type: 'info',
            })
        );
    };

    return (
        <div className="min-h-screen border-r border-[#DCE2EA] dark:border-dark-border bg-white dark:bg-dark-bg">
            {/* Sticky Header matching Bluesky settings chrome */}
            <div className="sticky top-0 z-10 bg-white dark:bg-dark-bg border-b border-[#DCE2EA] dark:border-dark-border px-5 py-1 min-h-[52px] flex items-center gap-2">
                <div className="w-[33px] flex items-center">
                    <button
                        type="button"
                        aria-label={t('common.go_back', 'Go back')}
                        onClick={() => navigate('/settings')}
                        className="flex items-center justify-center w-[33px] h-[33px] -ml-[3px] rounded-full hover:bg-gray-100 dark:hover:bg-dark-surface transition-colors cursor-pointer"
                    >
                        <svg fill="none" viewBox="0 0 24 24" width="24" height="24" className="text-[#526580] dark:text-dark-text-secondary">
                            <path
                                fill="currentColor"
                                fillRule="evenodd"
                                clipRule="evenodd"
                                d="M3 12a1 1 0 0 1 .293-.707l6-6a1 1 0 0 1 1.414 1.414L6.414 11H20a1 1 0 1 1 0 2H6.414l4.293 4.293a1 1 0 0 1-1.414 1.414l-6-6A1 1 0 0 1 3 12Z"
                            />
                        </svg>
                    </button>
                </div>
                <h1 className="flex-1 text-[18.8px] leading-[22px] tracking-[0.25px] font-semibold text-black dark:text-dark-text">
                    {t('settings.beta_features', 'Beta features')}
                </h1>
            </div>

            <div className="px-5 py-4">
                {/* Master opt-in row */}
                <button
                    type="button"
                    role="checkbox"
                    aria-checked={betaEnabled}
                    aria-label={t('beta_features.enable_title', 'Enable beta features')}
                    onClick={handleToggleBeta}
                    className="w-full flex items-center justify-between gap-4 text-left cursor-pointer"
                >
                    <div className="flex flex-col min-w-0">
                        <span className="text-[15px] leading-[20px] tracking-[0.25px] font-semibold text-black dark:text-dark-text">
                            {t('beta_features.enable_title', 'Enable beta features')}
                        </span>
                        <span className="text-[13.1px] leading-[18px] tracking-[0.25px] text-[#405168] dark:text-dark-text-secondary mt-0.5">
                            {t('beta_features.enable_desc', 'Get early access to experimental features we’re testing.')}
                        </span>
                    </div>
                    <span
                        className={cn(
                            'w-[22px] h-[22px] rounded-[6px] flex items-center justify-center shrink-0 transition-colors border',
                            betaEnabled
                                ? 'bg-[#006AFF] border-[#006AFF] text-white'
                                : 'bg-white dark:bg-dark-bg border-[#C0CAD8] dark:border-dark-border'
                        )}
                    >
                        {betaEnabled && (
                            <svg fill="none" viewBox="0 0 24 24" width="14" height="14">
                                <path
                                    fill="currentColor"
                                    fillRule="evenodd"
                                    clipRule="evenodd"
                                    d="M19.707 6.293a1 1 0 0 1 0 1.414l-9 9a1 1 0 0 1-1.414 0l-5-5a1 1 0 1 1 1.414-1.414L10 14.586l8.293-8.293a1 1 0 0 1 1.414 0Z"
                                />
                            </svg>
                        )}
                    </span>
                </button>

                {/* Info admonition box */}
                <div className="mt-3 flex items-start gap-2.5 p-3 rounded-[10px] border border-[#DCE2EA] dark:border-dark-border bg-white dark:bg-dark-surface/40">
                    <svg
                        fill="none"
                        viewBox="0 0 24 24"
                        width="18"
                        height="18"
                        className="text-[#405168] dark:text-dark-text-secondary shrink-0 mt-[1px]"
                    >
                        <path
                            fill="currentColor"
                            fillRule="evenodd"
                            clipRule="evenodd"
                            d="M12 4a8 8 0 1 0 0 16 8 8 0 0 0 0-16ZM2 12C2 6.477 6.477 2 12 2s10 4.477 10 10-4.477 10-10 10S2 17.523 2 12Zm10-5a1 1 0 1 0 0 2 1 1 0 0 0 0-2Zm-1 4a1 1 0 1 1 2 0v5a1 1 0 1 1-2 0v-5Z"
                        />
                    </svg>
                    <p className="text-[13.1px] leading-[18px] tracking-[0.25px] text-[#232E3E] dark:text-dark-text-secondary">
                        {t(
                            'beta_features.warning',
                            'Beta features may be unstable. Some changes may require reloading the app. Some beta features may not work properly with ad blockers or VPNs enabled.'
                        )}
                    </p>
                </div>

                {/* Share feedback button */}
                <div className="mt-4">
                    <button
                        type="button"
                        disabled={!betaEnabled}
                        onClick={handleShareFeedback}
                        className={cn(
                            'inline-flex items-center gap-1.5 px-3.5 py-2 rounded-[8px] text-[13.1px] leading-[17px] font-semibold transition-colors',
                            betaEnabled
                                ? 'bg-[#E5F0FF] text-[#006AFF] hover:bg-[#D5E6FF] dark:bg-blue-900/40 dark:text-blue-300 cursor-pointer'
                                : 'bg-[#EFF5FF] text-[#9BBDF7] dark:bg-blue-950/30 dark:text-blue-800 cursor-not-allowed'
                        )}
                    >
                        <svg fill="none" viewBox="0 0 24 24" width="16" height="16">
                            <path
                                fill="currentColor"
                                fillRule="evenodd"
                                clipRule="evenodd"
                                d="M4 5a1 1 0 0 0-1 1v10a1 1 0 0 0 1 1h2a1 1 0 0 1 1 1v1.234l3.486-2.092a1 1 0 0 1 .514-.142h8a1 1 0 0 0 1-1V6a1 1 0 0 0-1-1H4ZM1 6a3 3 0 0 1 3-3h16a3 3 0 0 1 3 3v10a3 3 0 0 1-3 3h-7.72l-4.762 2.858A1 1 0 0 1 6 21v-2H4a3 3 0 0 1-3-3V6Zm7 4a1 1 0 0 1 1-1h6a1 1 0 1 1 0 2H9a1 1 0 0 1-1-1Zm0 3.5a1 1 0 0 1 1-1h3.5a1 1 0 1 1 0 2H9a1 1 0 0 1-1-1Z"
                            />
                        </svg>
                        <span>{t('beta_features.share_feedback', 'Share feedback')}</span>
                    </button>
                </div>

                {/* Current beta features list */}
                <h2 className="mt-7 mb-3 text-[15px] leading-[20px] tracking-[0.25px] font-semibold text-black dark:text-dark-text">
                    {t('beta_features.current_title', 'Current beta features')}
                </h2>

                <div className="flex flex-col gap-3">
                    <div className="w-full p-4 rounded-[12px] border border-[#DCE2EA] dark:border-dark-border bg-white dark:bg-dark-surface/40">
                        <div className="text-[15px] leading-[20px] tracking-[0.25px] font-semibold text-[#232E3E] dark:text-dark-text">
                            {t('beta_features.feed_rendering_title', 'Feed rendering improvements')}
                        </div>
                        <p className="mt-1 text-[13.1px] leading-[18px] tracking-[0.25px] text-[#405168] dark:text-dark-text-secondary">
                            {t(
                                'beta_features.feed_rendering_desc',
                                'Feeds and lists keep only nearby posts in the page, so performance stays steady however far you scroll.'
                            )}
                        </p>
                    </div>

                    <div className="w-full p-4 rounded-[12px] border border-[#DCE2EA] dark:border-dark-border bg-white dark:bg-dark-surface/40">
                        <div className="text-[15px] leading-[20px] tracking-[0.25px] font-semibold text-[#232E3E] dark:text-dark-text">
                            {t('beta_features.post_view_counts_title', 'Post view counts')}
                        </div>
                        <p className="mt-1 text-[13.1px] leading-[18px] tracking-[0.25px] text-[#405168] dark:text-dark-text-secondary">
                            {t(
                                'beta_features.post_view_counts_desc',
                                'See how often your posts were seen. No one else can see this number and it can be disabled from your content and media settings.'
                            )}
                        </p>
                    </div>
                </div>
            </div>
        </div>
    );
};

export default BetaFeaturesPage;
