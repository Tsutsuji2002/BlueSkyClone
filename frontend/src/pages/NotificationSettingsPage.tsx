import React from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useAppSelector } from '../hooks/useAppSelector';
import { useGetSettingsQuery } from '../redux/api/authApi';
import { RootState } from '../redux/store';
import { useDocumentTitle } from '../hooks/useDocumentTitle';
import {
    formatChatNotificationSummary,
    formatSocialNotificationSummary,
} from '../utils/notificationPreferences';

const NotificationSettingsPage: React.FC = () => {
    const navigate = useNavigate();
    const { t } = useTranslation();
    useGetSettingsQuery({ sync: true }, { refetchOnMountOrArgChange: true });
    const settings = useAppSelector((state: RootState) => state.auth.settings);
    const prefs = settings?.notificationPreferences;
    useDocumentTitle(t('notifications.settings_title', 'Notification Settings'));

    const notificationTypes = [
        {
            id: 'likes',
            ariaLabel: 'Settings for like notifications',
            label: t('notifications.likes', 'Likes'),
            desc: formatSocialNotificationSummary(prefs?.like, settings?.inAppNotifyLikes, settings?.pushNotifyLikes, true),
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="24" height="24">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M16.734 5.091c-1.238-.276-2.708.047-4.022 1.38a1 1 0 0 1-1.424 0C9.974 5.137 8.504 4.814 7.266 5.09c-1.263.282-2.379 1.206-2.92 2.556C3.33 10.18 4.252 14.84 12 19.348c7.747-4.508 8.67-9.168 7.654-11.7-.541-1.351-1.657-2.275-2.92-2.557Zm4.777 1.812c1.604 4-.494 9.69-9.022 14.47a1 1 0 0 1-.978 0C2.983 16.592.885 10.902 2.49 6.902c.779-1.942 2.414-3.334 4.342-3.764 1.697-.378 3.552.003 5.169 1.286 1.617-1.283 3.472-1.664 5.17-1.286 1.927.43 3.562 1.822 4.34 3.764Z"
                    />
                </svg>
            ),
        },
        {
            id: 'followers',
            ariaLabel: 'Settings for new follower notifications',
            label: t('notifications.followers', 'New followers'),
            desc: formatSocialNotificationSummary(prefs?.follow, settings?.inAppNotifyFollowers, settings?.pushNotifyFollowers, true),
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="24" height="24">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M12 4a2.5 2.5 0 1 0 0 5 2.5 2.5 0 0 0 0-5ZM7.5 6.5a4.5 4.5 0 1 1 9 0 4.5 4.5 0 0 1-9 0ZM12 14c-2.95 0-5.163 1.733-6.08 4.21a.47.47 0 0 0 .09.493.9.9 0 0 0 .687.297H11a1 1 0 1 1 0 2H6.697a2.9 2.9 0 0 1-2.219-1.011 2.46 2.46 0 0 1-.433-2.473C5.235 14.296 8.168 12 12 12c.787 0 1.54.097 2.252.282a1 1 0 1 1-.504 1.936A7 7 0 0 0 12 14Zm6 0a1 1 0 0 1 1 1v2h2a1 1 0 1 1 0 2h-2v2a1 1 0 1 1-2 0v-2h-2a1 1 0 1 1 0-2h2v-2a1 1 0 0 1 1-1Z"
                    />
                </svg>
            ),
        },
        {
            id: 'reply',
            ariaLabel: 'Settings for reply notifications',
            label: t('notifications.reply', 'Replies'),
            desc: formatSocialNotificationSummary(prefs?.reply, settings?.inAppNotifyReplies, settings?.pushNotifyReplies, true),
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="24" height="24">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M2.002 6a3 3 0 0 1 3-3h14a3 3 0 0 1 3 3v10a3 3 0 0 1-3 3H12.28l-4.762 2.858A1 1 0 0 1 6.002 21v-2h-1a3 3 0 0 1-3-3V6Zm3-1a1 1 0 0 0-1 1v10a1 1 0 0 0 1 1h2a1 1 0 0 1 1 1v1.234l3.486-2.092a1 1 0 0 1 .514-.142h7a1 1 0 0 0 1-1V6a1 1 0 0 0-1-1h-14Z"
                    />
                </svg>
            ),
        },
        {
            id: 'mention',
            ariaLabel: 'Settings for mention notifications',
            label: t('notifications.mention', 'Mentions'),
            desc: formatSocialNotificationSummary(prefs?.mention, settings?.inAppNotifyMentions, settings?.pushNotifyMentions, true),
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="24" height="24">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M12 4a8 8 0 1 0 4.21 14.804 1 1 0 0 1 1.054 1.7A9.96 9.96 0 0 1 12 22C6.477 22 2 17.523 2 12S6.477 2 12 2s10 4.477 10 10c0 1.104-.27 2.31-.949 3.243-.716.984-1.849 1.6-3.331 1.465a4.2 4.2 0 0 1-2.93-1.585c-.94 1.21-2.388 1.94-3.985 1.715-2.53-.356-4.04-2.91-3.682-5.458s2.514-4.586 5.044-4.23c.905.127 1.68.536 2.286 1.126a1 1 0 0 1 1.964.368l-.515 3.545v.002a2.22 2.22 0 0 0 1.999 2.526c.75.068 1.212-.21 1.533-.65.358-.493.566-1.245.566-2.067a8 8 0 0 0-8-8Zm-.112 5.13c-1.195-.168-2.544.819-2.784 2.529s.784 3.03 1.98 3.198 2.544-.819 2.784-2.529-.784-3.03-1.98-3.198Z"
                    />
                </svg>
            ),
        },
        {
            id: 'quote',
            ariaLabel: 'Settings for quote notifications',
            label: t('notifications.quote', 'Quotes'),
            desc: formatSocialNotificationSummary(prefs?.quote, settings?.inAppNotifyQuotes, settings?.pushNotifyQuotes, true),
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="24" height="24">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M2.004 5a1 1 0 0 1 1-1h7a1 1 0 0 1 1 1v8c0 2.585-1.162 4.335-2.316 5.417-.571.536-1.14.91-1.569 1.15a7 7 0 0 1-.738.36l-.016.006-.006.002h-.002l-.001.001L6.004 19l.351.936A1 1 0 0 1 5.004 19v-5h-2a1 1 0 0 1-1-1V5Zm5 12.234q.156-.127.316-.276c.846-.793 1.684-2.043 1.684-3.958V6h-5v6h2a1 1 0 0 1 1 1v4.234Zm6-12.234a1 1 0 0 1 1-1h7a1 1 0 0 1 1 1v8c0 2.585-1.162 4.335-2.316 5.417-.571.536-1.14.91-1.569 1.15a7 7 0 0 1-.738.36l-.016.006-.006.002h-.002l-.001.001-.352-.936.351.936A1 1 0 0 1 16.004 19v-5h-2a1 1 0 0 1-1-1V5Zm5 12.234V13a1 1 0 0 0-1-1h-2V6h5v7c0 1.915-.838 3.165-1.684 3.958q-.16.15-.316.276Z"
                    />
                </svg>
            ),
        },
        {
            id: 'repost',
            ariaLabel: 'Settings for repost notifications',
            label: t('notifications.repost', 'Reposts'),
            desc: formatSocialNotificationSummary(prefs?.repost, settings?.inAppNotifyReposts, settings?.pushNotifyReposts, true),
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="24" height="24">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M17.957 2.293a1 1 0 1 0-1.414 1.414L17.836 5H6a3 3 0 0 0-3 3v3a1 1 0 1 0 2 0V8a1 1 0 0 1 1-1h11.836l-1.293 1.293a1 1 0 0 0 1.414 1.414l2.47-2.47a1.75 1.75 0 0 0 0-2.474l-2.47-2.47ZM20 12a1 1 0 0 1 1 1v3a3 3 0 0 1-3 3H6.164l1.293 1.293a1 1 0 1 1-1.414 1.414l-2.47-2.47a1.75 1.75 0 0 1 0-2.474l2.47-2.47a1 1 0 0 1 1.414 1.414L6.164 17H18a1 1 0 0 0 1-1v-3a1 1 0 0 1 1-1Z"
                    />
                </svg>
            ),
        },
        {
            id: 'activity',
            ariaLabel: 'Settings for activity from others',
            label: t('notifications.activity', 'Activity from others'),
            desc: formatSocialNotificationSummary(prefs?.subscribedPost, settings?.inAppNotifyActivity, settings?.pushNotifyActivity, false),
            showChevron: true,
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="24" height="24">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M9.174 18.5c.412 1.165 1.52 2 2.826 2a3 3 0 0 0 2.826-2H9.174ZM12 4.5a5.31 5.31 0 0 0-5.301 5.042l-.179 3.59a3 3 0 0 1-.313 1.19L5.117 16.5h13.765l-1.088-2.177a3 3 0 0 1-.302-1.037l-.012-.155-.179-3.589A5.31 5.31 0 0 0 12 4.5ZM4.722 1.75a1 1 0 0 1 1.324 1.5 8.98 8.98 0 0 0-2.945 5.4 1 1 0 0 1-1.978-.297 11 11 0 0 1 3.6-6.602Zm13.142.088a1 1 0 0 1 1.412-.088 11 11 0 0 1 3.6 6.602 1 1 0 0 1-1.977.297 8.98 8.98 0 0 0-2.946-5.399 1 1 0 0 1-.09-1.412ZM21 16.692c0 .999-.81 1.808-1.81 1.808H16.9a5.001 5.001 0 0 1-9.798 0H4.81a1.81 1.81 0 0 1-1.8-1.624L3 16.692l.013-.21a1.8 1.8 0 0 1 .179-.6l1.227-2.454a1 1 0 0 0 .104-.396l.18-3.59a7.307 7.307 0 0 1 14.596 0l.18 3.589.01.103a1 1 0 0 0 .095.294l1.226 2.454.083.194q.108.297.108.616Z"
                    />
                </svg>
            ),
        },
        {
            id: 'likes_reposts',
            ariaLabel: 'Settings for notifications for likes of your reposts',
            label: t('notifications.likes_reposts', 'Likes of your reposts'),
            desc: formatSocialNotificationSummary(prefs?.likeViaRepost, settings?.inAppNotifyLikesOfReposts, settings?.pushNotifyLikesOfReposts, true),
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="24" height="24">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M3.92 19v-4.153a1 1 0 0 1 1-1H9l.103.005a1 1 0 0 1 0 1.99L9 15.847H7.285c.854.737 1.784 1.38 2.631 1.9.702.431 1.329.769 1.78.997l.291.143a25.6 25.6 0 0 0 3.67-2.326c2.144-1.642 4.073-3.756 4.315-6.023a1 1 0 0 1 1.988.212c-.336 3.154-2.89 5.717-5.086 7.398a27.6 27.6 0 0 1-4.34 2.704l-.078.038-.021.01-.007.003-.002.001-.001.001a1 1 0 0 1-.827.01v0h-.002l-.004-.002-.013-.006q-.016-.006-.045-.02l-.162-.075a27 27 0 0 1-2.503-1.361 22 22 0 0 1-2.95-2.143V19a1 1 0 0 1-2 0ZM2 10c0-2.214.696-3.971 1.833-5.184A5.7 5.7 0 0 1 8 3a7.1 7.1 0 0 1 4 1.228A7.1 7.1 0 0 1 16 3a5.68 5.68 0 0 1 3.469 1.185l.031-1.702a1 1 0 0 1 2 .035l-.081 4.5a1 1 0 0 1-1 .983H16.5a1 1 0 1 1 0-2h2.02A3.68 3.68 0 0 0 16 5a5.12 5.12 0 0 0-3.11 1.053 3 3 0 0 0-.155.129l-.029.025v.002l-.003.002-.072.064a1 1 0 0 1-1.338-.068l-.028-.025a3 3 0 0 0-.155-.13A5.12 5.12 0 0 0 8 5c-.982 0-1.965.392-2.708 1.185C4.554 6.97 4 8.214 4 10q0 .507.099 1.002l.075.328.02.1a1 1 0 0 1-1.925.5l-.03-.097-.102-.446A7 7 0 0 1 2 10Z"
                    />
                </svg>
            ),
        },
        {
            id: 'reposts_reposts',
            ariaLabel: 'Settings for notifications for reposts of your reposts',
            label: t('notifications.reposts_reposts', 'Reposts of your reposts'),
            desc: formatSocialNotificationSummary(prefs?.repostViaRepost, settings?.inAppNotifyRepostsOfReposts, settings?.pushNotifyRepostsOfReposts, true),
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="24" height="24">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M6.043 14.293a1 1 0 1 1 1.414 1.414L5.164 18l2.293 2.293.068.076a1 1 0 0 1-1.406 1.406l-.076-.068-2.47-2.47a1.75 1.75 0 0 1 0-2.474l2.47-2.47Zm6.22 0a1 1 0 0 1 1.414 1.414L12.384 17H18a1 1 0 0 0 1-1v-3a1 1 0 1 1 2 0v3a3 3 0 0 1-3 3h-5.616l1.293 1.293.068.076a1 1 0 0 1-1.406 1.406l-.076-.068-2.47-2.47a1.75 1.75 0 0 1 0-2.474l2.47-2.47ZM3 11V8a3 3 0 0 1 3-3h5.586l-1.293-1.293-.068-.076a1 1 0 0 1 1.406-1.406l.076.068 2.47 2.47.12.133a1.75 1.75 0 0 1 0 2.209l-.12.132-2.47 2.47a1 1 0 1 1-1.414-1.414L11.586 7H6a1 1 0 0 0-1 1v3a1 1 0 1 1-2 0Zm13.543-8.707a1 1 0 0 1 1.338-.068l.076.068 2.47 2.47.12.133a1.75 1.75 0 0 1 0 2.209l-.12.132-2.47 2.47a1 1 0 1 1-1.414-1.414L18.836 6l-2.293-2.293-.068-.076a1 1 0 0 1 .068-1.338Z"
                    />
                </svg>
            ),
        },
        {
            id: 'new_messages',
            ariaLabel: 'Settings for notifications for new messages',
            label: t('notifications.new_messages', 'New messages'),
            desc: formatChatNotificationSummary(prefs?.chat),
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="24" height="24">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M19.55 12a7.55 7.55 0 1 0-14.33 3.329c.142.287.193.623.125.957l-.618 3.007 3.131-.585.12-.018c.277-.029.552.022.793.137h0A7.5 7.5 0 0 0 12 19.55 7.55 7.55 0 0 0 19.55 12Zm2 0a9.55 9.55 0 0 1-13.48 8.703l-3.741.7a1.476 1.476 0 0 1-1.717-1.746l.741-3.608A9.55 9.55 0 1 1 21.55 12Z"
                    />
                </svg>
            ),
        },
        {
            id: 'new_message_requests',
            ariaLabel: 'Settings for notifications for new message requests',
            label: t('notifications.new_message_requests', 'New message requests'),
            desc: formatChatNotificationSummary(prefs?.chatRequest),
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="24" height="24">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M6.161 4H17.84c.527 0 .982 0 1.356.03.395.033.789.104 1.167.297a3 3 0 0 1 1.311 1.311c.193.378.264.772.296 1.167.031.375.031.83.031 1.356v7.678c0 .527 0 .981-.03 1.356-.033.395-.104.789-.297 1.167a3 3 0 0 1-1.311 1.311c-.378.193-.772.264-1.167.296-.375.031-.83.031-1.357.031H6.162c-.527 0-.981 0-1.356-.03-.395-.033-.789-.104-1.167-.297a3 3 0 0 1-1.311-1.311c-.193-.378-.264-.772-.296-1.167A18 18 0 0 1 2 15.838V8.162c0-.527 0-.981.03-1.356.033-.395.104-.789.297-1.167a3 3 0 0 1 1.311-1.311c.378-.193.772-.264 1.167-.296C5.18 4 5.635 4 6.161 4ZM5.046 6.018l6.32 5.172a1 1 0 0 0 1.267 0l6.321-5.172A20 20 0 0 0 17.8 6H6.2c-.525 0-.88 0-1.154.018Zm14.953 1.73-6.1 4.99a3 3 0 0 1-3.799 0L4 7.748V15.8c0 .577 0 .949.024 1.232.022.272.06.372.085.422a1 1 0 0 0 .437.437c.05.025.15.063.422.085C5.25 18 5.623 18 6.2 18h11.6c.577 0 .949 0 1.232-.024.272-.022.372-.06.422-.085a1 1 0 0 0 .437-.437c.025-.05.063-.15.085-.422C20 16.75 20 16.377 20 15.8V7.747Z"
                    />
                </svg>
            ),
        },
        {
            id: 'others',
            ariaLabel: 'Settings for notifications for everything else',
            label: t('notifications.others', 'Everything else'),
            desc: formatSocialNotificationSummary(prefs?.starterpackJoined, settings?.inAppNotifyOthers, settings?.pushNotifyOthers, false),
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="24" height="24">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M7 3a1 1 0 0 1 1 1v2h2a1 1 0 1 1 0 2H8v2a1 1 0 1 1-2 0V8H4a1 1 0 0 1 0-2h2V4a1 1 0 0 1 1-1Zm6 4a4 4 0 1 1 8 0 4 4 0 0 1-8 0Zm4-2a2 2 0 1 0 0 4 2 2 0 0 0 0-4ZM3 14a1 1 0 0 1 1-1h6a1 1 0 0 1 1 1v6a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1v-6Zm2 1v4h4v-4H5Zm9.171-.829a1 1 0 0 1 1.415 0L17 15.585l1.414-1.414a1 1 0 1 1 1.414 1.414L18.414 17l1.414 1.414a1 1 0 0 1-1.414 1.414L17 18.414l-1.415 1.414a1 1 0 0 1-1.414-1.414l1.415-1.415-1.415-1.414a1 1 0 0 1 0-1.414Z"
                    />
                </svg>
            ),
        },
    ];

    return (
        <div className="min-h-screen bg-white dark:bg-dark-bg border-r border-[#DCE2EA] dark:border-dark-border">
            {/* Header */}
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
                    {t('notifications.settings_title', 'Notification Settings')}
                </h1>
            </div>

            <div className="py-3 flex flex-col gap-2">
                {notificationTypes.map((item) => (
                    <button
                        key={item.id}
                        type="button"
                        aria-label={item.ariaLabel}
                        onClick={() => navigate(`/settings/notifications/${item.id}`, { state: { from: '/settings/notifications' } })}
                        className="w-full px-5 py-2 min-h-[48px] flex flex-row items-start gap-2 hover:bg-[#F9FAFB] dark:hover:bg-dark-surface/50 transition-colors text-left"
                    >
                        <div className="w-6 h-6 shrink-0 text-black dark:text-dark-text">
                            {item.icon}
                        </div>
                        <div className="flex-1 flex flex-col gap-[2px] min-w-0">
                            <span className="text-[15px] leading-[20px] tracking-[0.25px] font-normal text-black dark:text-dark-text">
                                {item.label}
                            </span>
                            <span className="text-[13.1px] leading-[17px] tracking-[0.25px] text-[#405168] dark:text-dark-text-secondary">
                                {item.desc}
                            </span>
                        </div>
                        {item.showChevron && (
                            <div className="w-[18px] h-[18px] shrink-0 text-[#667B99] dark:text-dark-text-secondary self-center">
                                <svg fill="none" viewBox="0 0 24 24" width="18" height="18">
                                    <path
                                        fill="currentColor"
                                        fillRule="evenodd"
                                        clipRule="evenodd"
                                        d="M8.293 3.293a1 1 0 0 1 1.414 0l8 8a1 1 0 0 1 0 1.414l-8 8a1 1 0 0 1-1.414-1.414L15.586 12 8.293 4.707a1 1 0 0 1 0-1.414Z"
                                    />
                                </svg>
                            </div>
                        )}
                    </button>
                ))}
            </div>
        </div>
    );
};

export default NotificationSettingsPage;
