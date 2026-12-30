import React from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useAppSelector } from '../hooks/useAppSelector';
import { useUpdateSettingsMutation } from '../redux/api/authApi';
import { RootState } from '../redux/store';
import { useDocumentTitle } from '../hooks/useDocumentTitle';
import { cn } from '../utils/classNames';

const BetaFeaturesPage: React.FC = () => {
    const navigate = useNavigate();
    const { t } = useTranslation();
    const settings = useAppSelector((state: RootState) => state.auth.settings);
    const [updateSettings] = useUpdateSettingsMutation();

    const enablePostViewCounts = settings?.enablePostViewCounts ?? true;
    const enableThreadNumbering = settings?.enableThreadNumbering ?? false;

    useDocumentTitle(t('settings.beta_features', 'Beta features'));

    const handleToggleViewCounts = () => {
        updateSettings({ enablePostViewCounts: !enablePostViewCounts });
    };

    const handleToggleThreadNumbering = () => {
        updateSettings({ enableThreadNumbering: !enableThreadNumbering });
    };

    return (
        <div className="min-h-screen border-r border-[#DCE2EA] dark:border-dark-border bg-white dark:bg-dark-bg">
            {/* Sticky Header matching Bluesky settings chrome */}
            <div className="sticky top-0 z-10 bg-white dark:bg-dark-bg border-b border-[#DCE2EA] dark:border-dark-border px-5 py-1 min-h-[52px] flex items-center gap-2">
                <div className="w-[33px] flex items-center">
                    <button
                        type="button"
                        aria-label="Go back"
                        onClick={() => navigate('/settings')}
                        className="flex items-center justify-center w-[33px] h-[33px] -ml-[3px] rounded-full hover:bg-gray-100 dark:hover:bg-dark-surface transition-colors"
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

            <div className="px-6 pt-6">
                <p className="text-[13.1px] leading-[18px] tracking-[0.25px] text-[#405168] dark:text-dark-text-secondary mb-4">
                    {t('beta_features.intro', 'Try experimental features before they roll out to everyone. You can turn these off at any time.')}
                </p>

                <div className="w-full rounded-[12px] overflow-hidden bg-[#F9FAFB] dark:bg-dark-surface">
                    <div className="p-4 flex flex-row items-center justify-between gap-4">
                        <div className="flex flex-col gap-1 min-w-0">
                            <div className="flex items-center gap-2">
                                <span className="text-[14px] leading-[18px] tracking-[0.25px] font-semibold text-[#232E3E] dark:text-dark-text">
                                    {t('beta_features.post_view_counts_title', 'Private post view counts')}
                                </span>
                                <span className="text-[11px] font-semibold uppercase tracking-wide px-1.5 py-0.5 rounded-full bg-blue-100 text-[#006AFF] dark:bg-blue-900/40">
                                    Beta
                                </span>
                            </div>
                            <span className="text-[13.1px] leading-[17px] tracking-[0.25px] text-[#405168] dark:text-dark-text-secondary">
                                {t('beta_features.post_view_counts_desc', 'Show view counts on your own posts inside thread details. Only you can see them.')}
                            </span>
                        </div>
                        <button
                            type="button"
                            role="checkbox"
                            aria-checked={enablePostViewCounts}
                            aria-label="Toggle private post view counts"
                            onClick={handleToggleViewCounts}
                            className="flex flex-row items-center gap-2 shrink-0 cursor-pointer"
                        >
                            <span
                                className={cn(
                                    'relative rounded-full h-[28px] w-[48px] p-[3px] flex items-center transition-colors duration-100',
                                    enablePostViewCounts ? 'bg-[#006AFF]' : 'bg-[#CBD5E1] dark:bg-dark-border'
                                )}
                            >
                                <span
                                    className={cn(
                                        'rounded-full bg-white h-[22px] w-[22px] shadow-sm transition-transform duration-100',
                                        enablePostViewCounts ? 'translate-x-[20px]' : 'translate-x-0'
                                    )}
                                />
                            </span>
                        </button>
                    </div>

                    <div className="w-full border-t border-[#DCE2EA] dark:border-dark-border" />

                    <div className="p-4 flex flex-row items-center justify-between gap-4">
                        <div className="flex flex-col gap-1 min-w-0">
                            <div className="flex items-center gap-2">
                                <span className="text-[14px] leading-[18px] tracking-[0.25px] font-semibold text-[#232E3E] dark:text-dark-text">
                                    {t('beta_features.thread_numbering_title', 'Automatic thread numbering')}
                                </span>
                                <span className="text-[11px] font-semibold uppercase tracking-wide px-1.5 py-0.5 rounded-full bg-blue-100 text-[#006AFF] dark:bg-blue-900/40">
                                    Beta
                                </span>
                            </div>
                            <span className="text-[13.1px] leading-[17px] tracking-[0.25px] text-[#405168] dark:text-dark-text-secondary">
                                {t('beta_features.thread_numbering_desc', 'Show 1/N badges on self-threads and automatically number posts when composing threads.')}
                            </span>
                        </div>
                        <button
                            type="button"
                            role="checkbox"
                            aria-checked={enableThreadNumbering}
                            aria-label="Toggle automatic thread numbering"
                            onClick={handleToggleThreadNumbering}
                            className="flex flex-row items-center gap-2 shrink-0 cursor-pointer"
                        >
                            <span
                                className={cn(
                                    'relative rounded-full h-[28px] w-[48px] p-[3px] flex items-center transition-colors duration-100',
                                    enableThreadNumbering ? 'bg-[#006AFF]' : 'bg-[#CBD5E1] dark:bg-dark-border'
                                )}
                            >
                                <span
                                    className={cn(
                                        'rounded-full bg-white h-[22px] w-[22px] shadow-sm transition-transform duration-100',
                                        enableThreadNumbering ? 'translate-x-[20px]' : 'translate-x-0'
                                    )}
                                />
                            </span>
                        </button>
                    </div>
                </div>
            </div>
        </div>
    );
};

export default BetaFeaturesPage;
