import React, { useMemo } from 'react';
import { useLocation, useNavigate, useParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useAppSelector } from '../hooks/useAppSelector';
import { useGetSettingsQuery, useUpdateSettingsMutation } from '../redux/api/authApi';
import {
    FiArrowLeft,
    FiHeart,
    FiUserPlus,
    FiMessageSquare,
    FiAtSign,
    FiRepeat,
    FiBell,
    FiCpu,
    FiCheck,
    FiMail,
    FiMessageCircle,
} from 'react-icons/fi';
import { RiDoubleQuotesL } from 'react-icons/ri';
import { BsArrowRepeat } from 'react-icons/bs';
import { NotificationPreferenceEntry, UserSettings } from '../types';
import { useDocumentTitle } from '../hooks/useDocumentTitle';

interface TypeMapping {
    atKey: string;
    notify?: keyof UserSettings;
    push?: keyof UserSettings;
    inApp?: keyof UserSettings;
    hasInApp: boolean;
    hasFilter: boolean;
}

const NotificationTypeSettingsPage: React.FC = () => {
    const navigate = useNavigate();
    const location = useLocation();
    useGetSettingsQuery({ sync: true });
    const [updateSettings] = useUpdateSettingsMutation();
    const { type } = useParams<{ type: string }>();
    const { t } = useTranslation();
    const { settings } = useAppSelector((state) => state.auth);

    const fieldMap = useMemo<Record<string, TypeMapping>>(
        () => ({
            likes: { atKey: 'like', notify: 'notifyLikes', push: 'pushNotifyLikes', inApp: 'inAppNotifyLikes', hasInApp: true, hasFilter: true },
            followers: { atKey: 'follow', notify: 'notifyFollowers', push: 'pushNotifyFollowers', inApp: 'inAppNotifyFollowers', hasInApp: true, hasFilter: true },
            reply: { atKey: 'reply', notify: 'notifyReplies', push: 'pushNotifyReplies', inApp: 'inAppNotifyReplies', hasInApp: true, hasFilter: true },
            mention: { atKey: 'mention', notify: 'notifyMentions', push: 'pushNotifyMentions', inApp: 'inAppNotifyMentions', hasInApp: true, hasFilter: true },
            quote: { atKey: 'quote', notify: 'notifyQuotes', push: 'pushNotifyQuotes', inApp: 'inAppNotifyQuotes', hasInApp: true, hasFilter: true },
            repost: { atKey: 'repost', notify: 'notifyReposts', push: 'pushNotifyReposts', inApp: 'inAppNotifyReposts', hasInApp: true, hasFilter: true },
            activity: { atKey: 'subscribedPost', notify: 'notifyActivity', push: 'pushNotifyActivity', inApp: 'inAppNotifyActivity', hasInApp: true, hasFilter: false },
            likes_reposts: { atKey: 'likeViaRepost', notify: 'notifyLikesOfReposts', push: 'pushNotifyLikesOfReposts', inApp: 'inAppNotifyLikesOfReposts', hasInApp: true, hasFilter: true },
            reposts_reposts: { atKey: 'repostViaRepost', notify: 'notifyRepostsOfReposts', push: 'pushNotifyRepostsOfReposts', inApp: 'inAppNotifyRepostsOfReposts', hasInApp: true, hasFilter: true },
            new_messages: { atKey: 'chat', hasInApp: false, hasFilter: true },
            new_message_requests: { atKey: 'chatRequest', hasInApp: false, hasFilter: true },
            others: { atKey: 'starterpackJoined', notify: 'notifyOthers', push: 'pushNotifyOthers', inApp: 'inAppNotifyOthers', hasInApp: true, hasFilter: false },
        }),
        []
    );

    const currentTypeKey = type && fieldMap[type] ? type : 'likes';
    const mapping = fieldMap[currentTypeKey];
    const prefEntry: NotificationPreferenceEntry | undefined = settings?.notificationPreferences?.[mapping.atKey];

    const pushEnabled = prefEntry?.push ?? (mapping.push && settings ? !!settings[mapping.push] : true);
    const inAppEnabled = mapping.hasInApp
        ? prefEntry?.list ?? (mapping.inApp && settings ? !!settings[mapping.inApp] : true)
        : false;
    const notifyEnabled = mapping.hasInApp ? pushEnabled || inAppEnabled : pushEnabled;
    const includeValue = prefEntry?.include || 'all';

    const buildUpdatedEntry = (next: Partial<NotificationPreferenceEntry>): NotificationPreferenceEntry => {
        const entry: NotificationPreferenceEntry = {
            push: next.push ?? pushEnabled,
        };
        if (mapping.hasInApp) {
            entry.list = next.list ?? inAppEnabled;
        }
        if (mapping.hasFilter) {
            entry.include = next.include ?? includeValue;
        }
        return entry;
    };

    const commitChange = (next: Partial<NotificationPreferenceEntry>) => {
        const entry = buildUpdatedEntry(next);
        const patch: Partial<UserSettings> = {
            notificationPreferences: {
                [mapping.atKey]: entry,
            },
        };
        if (mapping.push && entry.push !== undefined) {
            (patch as any)[mapping.push] = entry.push;
        }
        if (mapping.inApp && entry.list !== undefined) {
            (patch as any)[mapping.inApp] = entry.list;
        }
        if (mapping.notify) {
            (patch as any)[mapping.notify] = !!(entry.push || entry.list);
        }
        updateSettings(patch);
    };

    const handleToggleNotify = () => {
        const target = !notifyEnabled;
        commitChange({
            push: target,
            ...(mapping.hasInApp ? { list: target } : {}),
        });
    };

    const typeConfig: Record<string, { icon: React.ReactNode; label: string; desc: string }> = {
        likes: { icon: <FiHeart size={24} />, label: t('notifications.likes', 'Likes'), desc: t('notifications.likes_desc') },
        followers: { icon: <FiUserPlus size={24} />, label: t('notifications.followers', 'New followers'), desc: t('notifications.followers_desc') },
        reply: { icon: <FiMessageSquare size={24} />, label: t('notifications.reply', 'Replies'), desc: t('notifications.reply_desc') },
        mention: { icon: <FiAtSign size={24} />, label: t('notifications.mention', 'Mentions'), desc: t('notifications.mention_desc') },
        quote: { icon: <RiDoubleQuotesL size={24} />, label: t('notifications.quote', 'Quotes'), desc: t('notifications.quote_desc') },
        repost: { icon: <FiRepeat size={24} />, label: t('notifications.repost', 'Reposts'), desc: t('notifications.repost_desc') },
        activity: { icon: <FiBell size={24} />, label: t('notifications.activity', 'Activity from others'), desc: t('notifications.activity_desc') },
        likes_reposts: { icon: <FiHeart size={24} />, label: t('notifications.likes_reposts', 'Likes of your reposts'), desc: t('notifications.likes_reposts_desc') },
        reposts_reposts: { icon: <BsArrowRepeat size={24} />, label: t('notifications.reposts_reposts', 'Reposts of your reposts'), desc: t('notifications.reposts_reposts_desc') },
        new_messages: {
            icon: <FiMessageCircle size={24} />,
            label: t('notifications.new_messages', 'New messages'),
            desc: t('notifications.new_messages_desc', 'Get notifications when you receive new direct messages.'),
        },
        new_message_requests: {
            icon: <FiMail size={24} />,
            label: t('notifications.new_message_requests', 'New message requests'),
            desc: t('notifications.new_message_requests_desc', 'Get notifications when someone sends you a new message request.'),
        },
        others: { icon: <FiCpu size={24} />, label: t('notifications.others', 'Everything else'), desc: t('notifications.others_desc') },
    };

    const currentType = typeConfig[currentTypeKey] || typeConfig.likes;
    const backTarget = (location.state as { from?: string } | null)?.from || '/settings/notifications';
    useDocumentTitle(currentType.label || t('settings.notifications'));

    const Toggle = ({ enabled, onToggle, label, sublabel }: { enabled: boolean; onToggle: () => void; label: string; sublabel?: string }) => (
        <label className="flex items-center gap-3 cursor-pointer group">
            <div className={`w-6 h-6 rounded flex items-center justify-center transition-colors border ${enabled ? 'bg-[#006AFF] border-[#006AFF]' : 'bg-white dark:bg-dark-bg border-[#DCE2EA] dark:border-gray-600'}`}>
                <input type="checkbox" className="hidden" checked={enabled} onChange={onToggle} />
                {enabled && <FiCheck className="text-white w-4 h-4" style={{ strokeWidth: 3 }} />}
            </div>
            <div className="flex flex-col">
                <span className="text-[15px] font-medium text-gray-900 dark:text-dark-text">{label}</span>
                {sublabel && <span className="text-xs text-[#405168] dark:text-dark-text-secondary">{sublabel}</span>}
            </div>
        </label>
    );

    const audienceOptions: Array<{ value: string; label: string }> =
        currentTypeKey === 'new_messages' && includeValue === 'accepted'
            ? [
                  { value: 'all', label: t('notifications.from_all', 'Everyone') },
                  { value: 'follows', label: t('notifications.from_followers', 'People I follow') },
                  { value: 'accepted', label: t('notifications.from_accepted', 'Accepted chats') },
              ]
            : [
                  { value: 'all', label: t('notifications.from_all', 'Everyone') },
                  { value: 'follows', label: t('notifications.from_followers', 'People I follow') },
              ];

    return (
        <div className="min-h-screen bg-white dark:bg-dark-bg border-r border-[#DCE2EA] dark:border-dark-border">
            {/* Header */}
            <div className="sticky top-0 z-20 bg-white dark:bg-dark-bg border-b border-[#DCE2EA] dark:border-dark-border px-5 py-1 min-h-[52px] flex items-center gap-3">
                <button
                    type="button"
                    aria-label="Go back"
                    onClick={() => navigate(backTarget)}
                    className="p-1.5 -ml-1.5 hover:bg-gray-100 dark:hover:bg-dark-surface rounded-full transition-colors"
                >
                    <FiArrowLeft size={20} className="text-[#526580] dark:text-dark-text" />
                </button>
                <h1 className="text-[18.8px] leading-[22px] tracking-[0.25px] font-semibold text-black dark:text-dark-text">
                    {t('notifications.settings_title', 'Notification Settings')}
                </h1>
            </div>

            <div className="p-5">
                <div className="flex gap-4 mb-6 pb-6 border-b border-[#DCE2EA] dark:border-dark-border">
                    <div className="text-black dark:text-dark-text mt-0.5">{currentType.icon}</div>
                    <div>
                        <h2 className="text-lg font-semibold text-black dark:text-dark-text mb-1">
                            {currentType.label}
                        </h2>
                        <p className="text-[14px] text-[#405168] dark:text-dark-text-secondary leading-relaxed">
                            {currentType.desc}
                        </p>
                    </div>
                </div>

                <div className="space-y-5 mb-6">
                    <h3 className="text-xs font-semibold text-[#405168] dark:text-dark-text-secondary uppercase tracking-wider">
                        {t('notifications.settings', 'Notification channels')}
                    </h3>
                    <Toggle
                        enabled={notifyEnabled}
                        onToggle={handleToggleNotify}
                        label={t('notifications.enabled', 'Enable notifications')}
                        sublabel={t('notifications.enabled_desc', 'Receive this type of notification')}
                    />
                    {mapping.hasInApp && (
                        <Toggle
                            enabled={inAppEnabled}
                            onToggle={() => commitChange({ list: !inAppEnabled })}
                            label={t('notifications.in_app', 'In-app')}
                            sublabel={t('notifications.in_app_desc', 'Show in your notification feed')}
                        />
                    )}
                    <Toggle
                        enabled={pushEnabled}
                        onToggle={() => commitChange({ push: !pushEnabled })}
                        label={t('notifications.push', 'Push notifications')}
                        sublabel={t('notifications.push_desc', 'Get push notifications on your device')}
                    />
                </div>

                {mapping.hasFilter && (
                    <div className="pt-5 border-t border-[#DCE2EA] dark:border-dark-border">
                        <h3 className="text-[15px] font-semibold text-black dark:text-dark-text mb-3">
                            {t('notifications.from', 'From')}
                        </h3>
                        <div className="flex flex-col gap-1">
                            {audienceOptions.map((opt) => {
                                const selected = includeValue === opt.value;
                                return (
                                    <button
                                        key={opt.value}
                                        type="button"
                                        role="radio"
                                        aria-checked={selected}
                                        onClick={() => commitChange({ include: opt.value })}
                                        className={`w-full flex items-center gap-3 p-3 rounded-full transition-colors text-left ${
                                            selected ? 'bg-[#E5F0FF] dark:bg-primary-900/30' : 'hover:bg-[#F9FAFB] dark:hover:bg-dark-surface/50'
                                        }`}
                                    >
                                        <span
                                            className={`flex items-center justify-center w-[25px] h-[25px] rounded-full border transition-colors ${
                                                selected
                                                    ? 'bg-[#006AFF] border-[#006AFF]'
                                                    : 'bg-[#F9FAFB] border-[#DCE2EA] dark:bg-dark-surface dark:border-dark-border'
                                            }`}
                                        >
                                            {selected && <span className="w-3 h-3 rounded-full bg-white" />}
                                        </span>
                                        <span className={`text-[15px] font-medium ${selected ? 'text-black dark:text-white' : 'text-[#232E3E] dark:text-dark-text'}`}>
                                            {opt.label}
                                        </span>
                                    </button>
                                );
                            })}
                        </div>
                    </div>
                )}
            </div>
        </div>
    );
};

export default NotificationTypeSettingsPage;
