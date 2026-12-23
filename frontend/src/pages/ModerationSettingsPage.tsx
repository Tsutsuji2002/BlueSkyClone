import React from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useSelector } from 'react-redux';
import { FiArrowLeft } from 'react-icons/fi';
import { RootState } from '../redux/store';
import { useGetSettingsQuery, useUpdateSettingsMutation } from '../redux/api/authApi';
import { useAppDispatch } from '../hooks/useAppDispatch';
import { openMutedWords } from '../redux/slices/modalsSlice';
import { moderationInboxService } from '../services/moderationInboxService';
import { useDocumentTitle } from '../hooks/useDocumentTitle';
import { cn } from '../utils/classNames';
import { UserSettings } from '../types';

const ChevronRightIcon: React.FC<{ size?: number; className?: string }> = ({ size = 16, className }) => (
    <svg fill="none" viewBox="0 0 24 24" width={size} height={size} className={cn('text-[#8798B0] shrink-0', className)}>
        <path
            fill="currentColor"
            fillRule="evenodd"
            clipRule="evenodd"
            d="M8.293 3.293a1 1 0 0 1 1.414 0l8 8a1 1 0 0 1 0 1.414l-8 8a1 1 0 0 1-1.414-1.414L15.586 12 8.293 4.707a1 1 0 0 1 0-1.414Z"
        />
    </svg>
);

const OFFICIAL_MODERATION_DID = 'did:plc:ar7c4by46qjdydhdevvrndac';

const ModerationSettingsPage: React.FC = () => {
    const navigate = useNavigate();
    const dispatch = useAppDispatch();
    const { t } = useTranslation();
    useDocumentTitle(t('moderation.title', 'Moderation'));

    // Pull latest ATProto moderation preferences from Bluesky PDS on page visit
    useGetSettingsQuery({ sync: true }, { refetchOnMountOrArgChange: true });
    const [updateSettings] = useUpdateSettingsMutation();
    const settings = useSelector((state: RootState) => state.auth.settings);

    const enableAdultContent = settings?.enableAdultContent ?? false;
    const adultContent = settings?.adultContentFilter ?? 'hide';
    const sexuallyExplicit = settings?.sexuallyExplicitFilter ?? 'warn';
    const graphicMedia = settings?.graphicMediaFilter ?? 'warn';
    const nonSexualNudity = settings?.nonSexualNudityFilter ?? 'show';

    const [inboxUnread, setInboxUnread] = React.useState(0);

    React.useEffect(() => {
        moderationInboxService
            .getUnreadCount()
            .then((count) => setInboxUnread(count || 0))
            .catch(() => setInboxUnread(0));
    }, []);

    const handleUpdate = (patch: Partial<UserSettings>) => {
        updateSettings(patch);
    };

    const moderationTools: Array<{
        key: string;
        label: string;
        testId: string;
        ariaLabel: string;
        to?: string;
        onClick?: () => void;
        icon: React.ReactNode;
    }> = [
        {
            key: 'interaction',
            label: t('moderation.interaction_settings', 'Interaction settings'),
            testId: 'interactionSettingsBtn',
            ariaLabel: 'View your default post interaction settings',
            to: '/moderation/interaction-settings',
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="20" height="20" className="text-[#405168] dark:text-dark-text-secondary">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M3 16.8V7.2c0-.544-.001-1.011.03-1.395.033-.395.104-.789.297-1.167a3 3 0 0 1 1.31-1.31c.379-.193.772-.265 1.168-.297C6.188 2.999 6.657 3 7.2 3H11a1 1 0 1 1 0 2H7.2c-.576 0-.949 0-1.232.023-.272.022-.373.06-.422.085a1 1 0 0 0-.437.437c-.025.05-.062.15-.085.422C5.001 6.251 5 6.623 5 7.2v9.6c0 .577.001.95.024 1.232.023.272.06.373.085.422a1 1 0 0 0 .437.437c.05.025.15.063.422.085.283.023.656.024 1.232.024h9.6c.576 0 .949-.001 1.232-.024.272-.022.373-.06.422-.085a1 1 0 0 0 .437-.437c.025-.049.062-.15.085-.422.023-.283.024-.655.024-1.232V13a1 1 0 1 1 2 0v3.8c0 .543.001 1.011-.03 1.395-.033.395-.104.788-.297 1.167a3 3 0 0 1-1.31 1.311c-.379.193-.772.264-1.168.296-.383.031-.852.031-1.395.031H7.2c-.543 0-1.012 0-1.395-.031-.396-.032-.789-.103-1.167-.296a3 3 0 0 1-1.31-1.311c-.194-.379-.265-.772-.298-1.167C3 17.81 3 17.343 3 16.8M16.629 2.957a3 3 0 0 1 4.242 0l.172.171a3 3 0 0 1 0 4.243L13 15.414a2 2 0 0 1-1.414.586H9a1 1 0 0 1-1-1v-2.586A2 2 0 0 1 8.586 11zM10 14h1.586l8.043-8.043a1 1 0 0 0 0-1.414l-.172-.172a1 1 0 0 0-1.414 0L10 12.414z"
                    />
                </svg>
            ),
        },
        {
            key: 'muted-words',
            label: t('moderation.muted_words_tags', 'Muted words & tags'),
            testId: 'mutedWordsBtn',
            ariaLabel: 'Open muted words and tags settings',
            onClick: () => dispatch(openMutedWords()),
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="20" height="20" className="text-[#405168] dark:text-dark-text-secondary">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M3 4a1 1 0 0 1 1-1h16a1 1 0 0 1 1 1v4a1 1 0 0 1-.293.707L15 14.414V20a1 1 0 0 1-.758.97l-4 1A1 1 0 0 1 9 21v-6.586L3.293 8.707A1 1 0 0 1 3 8V4Zm2 1v2.586l5.707 5.707A1 1 0 0 1 11 14v5.72l2-.5V14a1 1 0 0 1 .293-.707L19 7.586V5H5Z"
                    />
                </svg>
            ),
        },
        {
            key: 'modlists',
            label: t('moderation.moderation_lists', 'Moderation lists'),
            testId: 'moderationlistsBtn',
            ariaLabel: 'View your moderation lists',
            to: '/moderation/modlists',
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="20" height="20" className="text-[#405168] dark:text-dark-text-secondary">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M8 5a2 2 0 1 0 0 4 2 2 0 0 0 0-4ZM4 7a4 4 0 1 1 8 0 4 4 0 0 1-8 0Zm13-1a1.5 1.5 0 1 0 0 3 1.5 1.5 0 0 0 0-3Zm-3.5 1.5a3.5 3.5 0 1 1 7 0 3.5 3.5 0 0 1-7 0Zm5.826 7.376c-.919-.779-2.052-1.03-3.1-.787a1 1 0 0 1-.451-1.949c1.671-.386 3.45.028 4.844 1.211 1.397 1.185 2.348 3.084 2.524 5.579a1 1 0 0 1-.997 1.07H18a1 1 0 1 1 0-2h3.007c-.29-1.47-.935-2.49-1.681-3.124ZM3.126 19h9.747c-.61-3.495-2.867-5-4.873-5s-4.263 1.505-4.873 5ZM8 12c3.47 0 6.64 2.857 6.998 7.93A1 1 0 0 1 14 21H2a1 1 0 0 1-.998-1.07C1.36 14.857 4.53 12 8 12Z"
                    />
                </svg>
            ),
        },
        {
            key: 'muted-accounts',
            label: t('moderation.muted_accounts', 'Muted accounts'),
            testId: 'mutedAccountsBtn',
            ariaLabel: 'View your muted accounts',
            to: '/moderation/muted-accounts',
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="20" height="20" className="text-[#405168] dark:text-dark-text-secondary">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M12 4a2.5 2.5 0 1 0 0 5 2.5 2.5 0 0 0 0-5ZM7.5 6.5a4.5 4.5 0 1 1 9 0 4.5 4.5 0 0 1-9 0ZM5.678 19h12.644c-.71-2.909-3.092-5-6.322-5s-5.613 2.091-6.322 5Zm-2.174.906C3.917 15.521 7.242 12 12 12s8.083 3.521 8.496 7.906A1 1 0 0 1 19.5 21h-15a1 1 0 0 1-.996-1.094Z"
                    />
                </svg>
            ),
        },
        {
            key: 'blocked-accounts',
            label: t('moderation.blocked_accounts', 'Blocked accounts'),
            testId: 'blockedAccountsBtn',
            ariaLabel: 'View your blocked accounts',
            to: '/moderation/blocked-accounts',
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="20" height="20" className="text-[#405168] dark:text-dark-text-secondary">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M12 4a8 8 0 0 0-6.32 12.906L16.906 5.68A7.96 7.96 0 0 0 12 4Zm6.32 3.094L7.094 18.32A8 8 0 0 0 18.32 7.094ZM2 12C2 6.477 6.477 2 12 2a9.97 9.97 0 0 1 7.071 2.929A9.97 9.97 0 0 1 22 12c0 5.523-4.477 10-10 10a9.97 9.97 0 0 1-7.071-2.929A9.97 9.97 0 0 1 2 12Z"
                    />
                </svg>
            ),
        },
        {
            key: 'verification-settings',
            label: t('moderation.verification_settings', 'Verification settings'),
            testId: 'verificationSettingsBtn',
            ariaLabel: 'Manage verification settings',
            to: '/moderation/verification-settings',
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="20" height="20" className="text-[#405168] dark:text-dark-text-secondary">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M12 4a8 8 0 1 0 0 16 8 8 0 0 0 0-16ZM2 12C2 6.477 6.477 2 12 2s10 4.477 10 10-4.477 10-10 10S2 17.523 2 12Zm13.633-3.274a1 1 0 0 1 .141 1.407l-4.5 5.5a1 1 0 0 1-1.481.074l-2-2a1 1 0 1 1 1.414-1.414l1.219 1.219 3.8-4.645a1 1 0 0 1 1.407-.141Z"
                    />
                </svg>
            ),
        },
    ];

    const filterCategories: Array<{
        key: keyof Pick<
            UserSettings,
            'adultContentFilter' | 'sexuallyExplicitFilter' | 'graphicMediaFilter' | 'nonSexualNudityFilter'
        >;
        title: string;
        description: string;
        ariaCategory: string;
        value: string;
    }> = [
        {
            key: 'adultContentFilter',
            title: t('moderation.adult_content', 'Adult Content'),
            description: t('moderation.adult_content_desc', 'Explicit sexual images.'),
            ariaCategory: 'adult content',
            value: adultContent,
        },
        {
            key: 'sexuallyExplicitFilter',
            title: t('moderation.sexually_explicit', 'Sexually Suggestive'),
            description: t('moderation.sexually_explicit_desc', 'Does not include nudity.'),
            ariaCategory: 'sexually suggestive',
            value: sexuallyExplicit,
        },
        {
            key: 'graphicMediaFilter',
            title: t('moderation.graphic_media', 'Graphic Media'),
            description: t('moderation.graphic_media_desc', 'Explicit or potentially disturbing media.'),
            ariaCategory: 'graphic media',
            value: graphicMedia,
        },
        {
            key: 'nonSexualNudityFilter',
            title: t('moderation.non_sexual_nudity', 'Non-sexual Nudity'),
            description: t('moderation.non_sexual_nudity_desc', 'E.g. artistic nudes.'),
            ariaCategory: 'non-sexual nudity',
            value: nonSexualNudity,
        },
    ];

    return (
        <div className="min-h-screen border-r border-[#DCE2EA] dark:border-dark-border bg-white dark:bg-dark-bg">
            {/* Header */}
            <div className="sticky top-0 z-20 bg-white/95 dark:bg-dark-bg/95 backdrop-blur-md border-b border-[#DCE2EA] dark:border-dark-border px-4 py-3 flex items-center gap-4">
                <button
                    onClick={() => navigate(-1)}
                    aria-label="Back"
                    className="p-1.5 hover:bg-gray-100 dark:hover:bg-dark-surface rounded-full transition-colors"
                >
                    <FiArrowLeft size={20} className="text-[#232E3E] dark:text-dark-text" />
                </button>
                <h1 className="text-[19px] font-bold text-[#232E3E] dark:text-dark-text tracking-tight">
                    {t('moderation.title', 'Moderation')}
                </h1>
            </div>

            <div className="pt-6 px-6">
                {/* Moderation inbox */}
                <Link
                    to="/moderation/inbox"
                    aria-label="View your moderation inbox"
                    data-testid="moderationInboxBtn"
                    className="flex flex-row items-center justify-start mb-6 rounded-[12px] overflow-hidden bg-[#F9FAFB] dark:bg-dark-surface hover:bg-[#F3F4F6] dark:hover:bg-dark-surface/80 transition-colors"
                >
                    <div className="w-full flex flex-row items-center justify-between p-4 gap-2">
                        <div className="flex flex-row items-center gap-3">
                            <svg fill="none" viewBox="0 0 24 24" width="20" height="20" className="text-[#405168] dark:text-dark-text-secondary">
                                <path
                                    fill="currentColor"
                                    fillRule="evenodd"
                                    clipRule="evenodd"
                                    d="M19 14h-2.417a5 5 0 0 1-9.166 0H5v4a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-4Zm0-8a1 1 0 0 0-.898-.995L18 5H6a1 1 0 0 0-1 1v6h3.126a1 1 0 0 1 .969.751 3.001 3.001 0 0 0 5.81 0l.056-.16a1 1 0 0 1 .913-.591H19V6Zm2 12a3 3 0 0 1-3 3H6a3 3 0 0 1-3-3V6a3 3 0 0 1 3-3h12l.154.004A3 3 0 0 1 21 6v12Z"
                                />
                            </svg>
                            <span className="text-[13.1px] leading-[17px] tracking-[0.25px] font-semibold text-black dark:text-dark-text">
                                {t('moderation.inbox_title', 'Moderation inbox')}
                            </span>
                        </div>
                        <div className="flex flex-row items-center gap-3">
                            {inboxUnread > 0 && (
                                <span className="text-[12px] font-semibold px-2 py-0.5 rounded-full bg-blue-100 text-[#006AFF] dark:bg-blue-900/40">
                                    {inboxUnread}
                                </span>
                            )}
                            <ChevronRightIcon size={16} />
                        </div>
                    </div>
                </Link>

                {/* Moderation tools */}
                <h2 className="text-[15px] leading-[20px] tracking-[0.25px] font-semibold text-[#232E3E] dark:text-dark-text pb-3">
                    {t('moderation.moderation_tools', 'Moderation tools')}
                </h2>
                <div className="w-full rounded-[12px] overflow-hidden bg-[#F9FAFB] dark:bg-dark-surface">
                    {moderationTools.map((tool, index) => {
                        const rowInner = (
                            <div className="w-full flex flex-row items-center justify-between p-4 gap-2">
                                <div className="flex flex-row items-center gap-3">
                                    {tool.icon}
                                    <span className="text-[13.1px] leading-[17px] tracking-[0.25px] font-semibold text-black dark:text-dark-text">
                                        {tool.label}
                                    </span>
                                </div>
                                <div className="flex flex-row items-center gap-3">
                                    <ChevronRightIcon size={16} />
                                </div>
                            </div>
                        );

                        return (
                            <React.Fragment key={tool.key}>
                                {index > 0 && <div className="w-full border-t border-[#DCE2EA] dark:border-dark-border" />}
                                {tool.to ? (
                                    <Link
                                        to={tool.to}
                                        aria-label={tool.ariaLabel}
                                        data-testid={tool.testId}
                                        className="flex flex-row items-center justify-start hover:bg-[#F3F4F6] dark:hover:bg-dark-surface/80 transition-colors"
                                    >
                                        {rowInner}
                                    </Link>
                                ) : (
                                    <button
                                        type="button"
                                        onClick={tool.onClick}
                                        aria-label={tool.ariaLabel}
                                        data-testid={tool.testId}
                                        className="w-full flex flex-row items-center justify-center text-left hover:bg-[#F3F4F6] dark:hover:bg-dark-surface/80 transition-colors"
                                    >
                                        {rowInner}
                                    </button>
                                )}
                            </React.Fragment>
                        );
                    })}
                </div>

                {/* Content filters */}
                <h2 className="text-[15px] leading-[20px] tracking-[0.25px] font-semibold text-[#232E3E] dark:text-dark-text pt-6 pb-3">
                    {t('moderation.content_filtering', 'Content filters')}
                </h2>
                <div className="w-full rounded-[12px] overflow-hidden bg-[#F9FAFB] dark:bg-dark-surface">
                    {/* Enable adult content toggle */}
                    <div className="p-4 flex flex-row items-center justify-between">
                        <span className="text-[13.1px] leading-[17px] tracking-[0.25px] font-semibold text-[#232E3E] dark:text-dark-text">
                            {t('moderation.enable_adult_content', 'Enable adult content')}
                        </span>
                        <button
                            type="button"
                            role="checkbox"
                            aria-checked={enableAdultContent}
                            aria-label="Toggle to enable or disable adult content"
                            onClick={() => handleUpdate({ enableAdultContent: !enableAdultContent })}
                            className="flex flex-row items-center gap-2 cursor-pointer"
                        >
                            {enableAdultContent && (
                                <span className="text-[13.1px] leading-[17px] tracking-[0.25px] text-[#405168] dark:text-dark-text-secondary">
                                    {t('moderation.enabled', 'Enabled')}
                                </span>
                            )}
                            <span
                                className={cn(
                                    'relative rounded-full h-[28px] w-[48px] p-[3px] flex items-center transition-colors duration-100',
                                    enableAdultContent ? 'bg-[#006AFF]' : 'bg-[#CBD5E1] dark:bg-dark-border'
                                )}
                            >
                                <span
                                    className={cn(
                                        'rounded-full bg-white h-[22px] w-[22px] shadow-sm transition-transform duration-100',
                                        enableAdultContent ? 'translate-x-[20px]' : 'translate-x-0'
                                    )}
                                />
                            </span>
                        </button>
                    </div>

                    {/* Individual content filters */}
                    {enableAdultContent &&
                        filterCategories.map((cat) => (
                            <React.Fragment key={cat.key}>
                                <div className="w-full border-t border-[#DCE2EA] dark:border-dark-border" />
                                <div className="p-4 flex flex-col gap-2">
                                    <div className="flex flex-col gap-1">
                                        <span className="text-[13.1px] leading-[17px] tracking-[0.25px] font-semibold text-black dark:text-dark-text">
                                            {cat.title}
                                        </span>
                                        <span className="text-[13.1px] leading-[17px] tracking-[0.25px] text-[#405168] dark:text-dark-text-secondary">
                                            {cat.description}
                                        </span>
                                    </div>
                                    <div className="min-h-[35px] w-full">
                                        <div
                                            role="radiogroup"
                                            aria-label={`Configure content filtering setting for category: ${cat.ariaCategory}`}
                                            className="w-full flex flex-row rounded-[8px] overflow-hidden border border-[#DCE2EA] dark:border-dark-border"
                                        >
                                            {[
                                                { label: t('moderation.show', 'Show'), val: 'show' },
                                                { label: t('moderation.warn', 'Warn'), val: 'warn' },
                                                { label: t('moderation.hide', 'Hide'), val: 'hide' },
                                            ].map((opt, idx) => {
                                                const isActive = cat.value === opt.val;
                                                return (
                                                    <button
                                                        key={opt.val}
                                                        type="button"
                                                        role="radio"
                                                        aria-checked={isActive}
                                                        aria-label={opt.label}
                                                        onClick={() => handleUpdate({ [cat.key]: opt.val })}
                                                        className={cn(
                                                            'flex-1 p-3 text-center text-[13.1px] leading-[17px] tracking-[0.25px] font-semibold transition-colors',
                                                            idx > 0 && 'border-l border-[#DCE2EA] dark:border-dark-border',
                                                            isActive
                                                                ? 'bg-[#313F54] text-white dark:bg-white dark:text-[#111827]'
                                                                : 'bg-white text-[#405168] hover:bg-gray-50 dark:bg-dark-bg dark:text-dark-text-secondary dark:hover:bg-dark-surface'
                                                        )}
                                                    >
                                                        {opt.label}
                                                    </button>
                                                );
                                            })}
                                        </div>
                                    </div>
                                </div>
                            </React.Fragment>
                        ))}
                </div>

                {/* Advanced */}
                <h2 className="text-[15px] leading-[20px] tracking-[0.25px] font-semibold text-[#232E3E] dark:text-dark-text pt-6 pb-3">
                    {t('moderation.advanced', 'Advanced')}
                </h2>
                <div className="rounded-[8px] bg-[#F9FAFB] dark:bg-dark-surface hover:bg-[#F3F4F6] dark:hover:bg-dark-surface/80 transition-colors">
                    <div
                        role="link"
                        tabIndex={0}
                        aria-label="View the labeling service provided by @moderation.bsky.app"
                        onClick={() => navigate(`/profile/${OFFICIAL_MODERATION_DID}`)}
                        onKeyDown={(e) => {
                            if (e.key === 'Enter' || e.key === ' ') {
                                e.preventDefault();
                                navigate(`/profile/${OFFICIAL_MODERATION_DID}`);
                            }
                        }}
                        className="flex flex-row gap-3 w-full py-4 pl-4 pr-3 overflow-hidden rounded-[8px] cursor-pointer items-center"
                    >
                        <div className="relative w-[40px] h-[40px] shrink-0">
                            <svg width="40" height="40" viewBox="0 0 32 32" fill="none" className="rounded-[8px] overflow-hidden">
                                <rect x="0" y="0" width="32" height="32" rx="3" fill="rgb(105, 0, 255)" />
                                <path
                                    d="M24 9.75L16 7L8 9.75V15.9123C8 20.8848 12 23 16 25.1579C20 23 24 20.8848 24 15.9123V9.75Z"
                                    stroke="white"
                                    strokeWidth="2"
                                    strokeLinecap="square"
                                    strokeLinejoin="round"
                                />
                            </svg>
                            <div className="absolute inset-0 border border-[#DCE2EA]/60 dark:border-dark-border rounded-[8px] pointer-events-none" />
                        </div>
                        <div className="flex-1 flex flex-row gap-3 items-center justify-between min-w-0">
                            <div className="flex flex-col gap-[2px] flex-1 min-w-0">
                                <span className="text-[15px] leading-[17px] tracking-[0.25px] font-semibold text-black dark:text-dark-text">
                                    {t('moderation.bsky_moderation_service', 'Bluesky Moderation Service')}
                                </span>
                                <span className="text-[13.1px] leading-[17px] tracking-[0.25px] text-black dark:text-dark-text-secondary line-clamp-2">
                                    {t('moderation.bsky_moderation_service_desc', 'Official Bluesky moderation service.')}{' '}
                                    <a
                                        href="https://bsky.social/about/support/community-guidelines"
                                        target="_blank"
                                        rel="noopener noreferrer"
                                        onClick={(e) => e.stopPropagation()}
                                        className="text-[#006AFF] hover:underline"
                                    >
                                        bsky.social/about/suppor...
                                    </a>
                                </span>
                            </div>
                            <ChevronRightIcon size={20} className="z-10" />
                        </div>
                    </div>
                </div>

                <div className="h-[150px]" />
            </div>
        </div>
    );
};

export default ModerationSettingsPage;
