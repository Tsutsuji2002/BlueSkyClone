import React from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useAppSelector } from '../hooks/useAppSelector';
import { useAppDispatch } from '../hooks/useAppDispatch';
import { logoutAll } from '../redux/slices/authSlice';
import { useLogoutMutation } from '../redux/api/authApi';
import { RootState } from '../redux/store';
import ConfirmModal from '../components/common/ConfirmModal';
import Avatar from '../components/common/Avatar';
import { useDocumentTitle } from '../hooks/useDocumentTitle';
import SwitchAccountSection from '../components/settings/SwitchAccountSection';

const SettingsChevronIcon: React.FC = () => (
    <svg fill="none" viewBox="0 0 24 24" width="18" height="18" className="text-[#667B99] dark:text-dark-text-secondary shrink-0">
        <path
            fill="currentColor"
            fillRule="evenodd"
            clipRule="evenodd"
            d="M8.293 3.293a1 1 0 0 1 1.414 0l8 8a1 1 0 0 1 0 1.414l-8 8a1 1 0 0 1-1.414-1.414L15.586 12 8.293 4.707a1 1 0 0 1 0-1.414Z"
        />
    </svg>
);

const SettingsPage: React.FC = () => {
    const navigate = useNavigate();
    const dispatch = useAppDispatch();
    const [logoutMutation] = useLogoutMutation();
    const [showLogoutConfirm, setShowLogoutConfirm] = React.useState(false);
    const { t } = useTranslation();
    const user = useAppSelector((state: RootState) => state.auth.user);

    useDocumentTitle(t('settings.title', 'Settings'));

    const handleConfirmLogout = async () => {
        try {
            await logoutMutation().unwrap();
        } catch (err) {
            console.error('Logout failed:', err);
        } finally {
            dispatch(logoutAll());
            navigate('/welcome');
        }
    };

    const settingsItems: Array<{
        id: string;
        label: string;
        route: string;
        icon: React.ReactNode;
    }> = [
        {
            id: 'account',
            label: t('settings.account', 'Account'),
            route: '/settings/account',
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="20" height="20">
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
            id: 'privacy',
            label: t('settings.privacy', 'Privacy and security'),
            route: '/settings/privacy',
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="20" height="20">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M9 7a3 3 0 1 1 6 0v2H9V7Zm8 2V7A5 5 0 0 0 7 7v2H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-8a2 2 0 0 0-2-2h-1Zm-5 4a1.5 1.5 0 0 0-.75 2.799V17a.75.75 0 0 0 1.5 0v-1.201A1.5 1.5 0 0 0 12 13Zm-6-2v8h12v-8H6Z"
                    />
                </svg>
            ),
        },
        {
            id: 'moderation',
            label: t('settings.moderation_tools', 'Moderation tools'),
            route: '/moderation',
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="20" height="20">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M12 2a1.75 1.75 0 0 1 1.75 1.75v6.5h.75V4.5a1.75 1.75 0 1 1 3.5 0v6.75h.5V8.75a1.75 1.75 0 1 1 3.5 0v5.75A7.5 7.5 0 0 1 14.5 22h-2.172a6 6 0 0 1-4.242-1.757l-4.5-4.5a1.75 1.75 0 0 1 2.474-2.475L8.25 15.46V5.5a1.75 1.75 0 1 1 3.5 0v4.75h.25v-6.5A1.75 1.75 0 0 1 12 2Zm-1.75 3.5v6.75a1 1 0 0 1-2 0V5.5v11.672a1 1 0 0 1-1.707.707L4.975 16.31l-.001.001 4.5 4.5A4 4 0 0 0 12.328 20H14.5A5.5 5.5 0 0 0 20 14.5V8.75a.25.25 0 0 0-.5 0V12a1 1 0 0 1-2 0V4.5a.25.25 0 0 0-.5 0V11a1 1 0 0 1-2 0V3.75a.25.25 0 0 0-.5 0V11a1 1 0 0 1-2 0V5.5Z"
                    />
                </svg>
            ),
        },
        {
            id: 'notifications',
            label: t('settings.notifications', 'Notifications'),
            route: '/settings/notifications',
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="20" height="20">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M9.174 18.5c.412 1.165 1.52 2 2.826 2a3 3 0 0 0 2.826-2H9.174ZM12 4.5a5.31 5.31 0 0 0-5.301 5.042l-.179 3.59a3 3 0 0 1-.313 1.19L5.117 16.5h13.765l-1.088-2.177a3 3 0 0 1-.302-1.037l-.012-.155-.179-3.589A5.31 5.31 0 0 0 12 4.5ZM21 16.692c0 .999-.81 1.808-1.81 1.808H16.9a5.001 5.001 0 0 1-9.798 0H4.81a1.81 1.81 0 0 1-1.8-1.624L3 16.692l.013-.21a1.8 1.8 0 0 1 .179-.6l1.227-2.454a1 1 0 0 0 .104-.396l.18-3.59a7.307 7.307 0 0 1 14.596 0l.18 3.589.01.103a1 1 0 0 0 .095.294l1.226 2.454.083.194q.108.297.108.616Z"
                    />
                </svg>
            ),
        },
        {
            id: 'content',
            label: t('settings.content', 'Content and media'),
            route: '/settings/content',
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="20" height="20">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M3 6a3 3 0 0 1 3-3h12a3 3 0 0 1 3 3v12a3 3 0 0 1-3 3H6a3 3 0 0 1-3-3V6Zm3-1a1 1 0 0 0-1 1v2h14V6a1 1 0 0 0-1-1H6Zm13 5H5v8a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-8ZM8 12a1 1 0 0 1 1-1h2a1 1 0 0 1 1 1v2a1 1 0 0 1-1 1H9a1 1 0 0 1-1-1v-2Z"
                    />
                </svg>
            ),
        },
        {
            id: 'appearance',
            label: t('settings.appearance', 'Appearance'),
            route: '/settings/appearance',
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="20" height="20">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M4 5a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v2a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V5Zm2 0v2h9V5H6Zm12.5 1a1.5 1.5 0 0 1 1.5 1.5V11a2 2 0 0 1-2 2h-6v2h1a1 1 0 0 1 1 1v4a1 1 0 0 1-1 1h-3a1 1 0 0 1-1-1v-4a1 1 0 0 1 1-1h1v-2a2 2 0 0 1 2-2h6V7.5a.5.5 0 0 0-.5-.5H17v-1h1.5Z"
                    />
                </svg>
            ),
        },
        {
            id: 'accessibility',
            label: t('settings.accessibility', 'Accessibility'),
            route: '/settings/accessibility',
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="20" height="20">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M12 4a8 8 0 1 0 0 16 8 8 0 0 0 0-16ZM2 12C2 6.477 6.477 2 12 2s10 4.477 10 10-4.477 10-10 10S2 17.523 2 12Zm10-5.5a1.5 1.5 0 1 1 0 3 1.5 1.5 0 0 1 0-3ZM7.5 10a1 1 0 0 1 1-1h7a1 1 0 1 1 0 2h-2v6a1 1 0 1 1-2 0v-2.5h-1V17a1 1 0 1 1-2 0v-6h-1a1 1 0 0 1-1-1Z"
                    />
                </svg>
            ),
        },
        {
            id: 'language',
            label: t('settings.language', 'Languages'),
            route: '/settings/language',
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="20" height="20">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M4.062 11h2.961c.103-2.204.545-4.218 1.235-5.77a9 9 0 0 1 .188-.399A8 8 0 0 0 4.062 11ZM12 2C6.477 2 2 6.477 2 12s4.477 10 10 10 10-4.477 10-10S17.523 2 12 2Zm0 2c-.227 0-.518.1-.868.432-.354.337-.719.872-1.047 1.61-.561 1.263-.958 2.991-1.06 4.958h5.95c-.102-1.967-.499-3.695-1.06-4.958-.328-.738-.693-1.273-1.047-1.61C12.518 4.099 12.227 4 12 4Zm4.977 7c-.103-2.204-.545-4.218-1.235-5.77a10 10 0 0 0-.188-.399A8 8 0 0 1 19.938 11h-2.961Zm-2.003 2H9.026c.101 1.966.498 3.695 1.06 4.958.327.738.692 1.273 1.046 1.61.35.333.641.432.868.432s.518-.1.868-.432c.354-.337.719-.872 1.047-1.61.561-1.263.958-2.991 1.06-4.958Zm.58 6.169a9 9 0 0 0 .188-.399c.69-1.552 1.132-3.566 1.235-5.77h2.961a8 8 0 0 1-4.384 6.169Zm-7.108 0a10 10 0 0 1-.188-.399c-.69-1.552-1.132-3.566-1.235-5.77H4.062a8 8 0 0 0 4.384 6.169Z"
                    />
                </svg>
            ),
        },
        {
            id: 'beta-features',
            label: t('settings.beta_features', 'Beta features'),
            route: '/settings/beta-features',
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="20" height="20">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M9 3a1 1 0 0 0 0 2h.5v4.142L4.29 17.48A2.5 2.5 0 0 0 6.41 21h11.18a2.5 2.5 0 0 0 2.12-3.52L14.5 9.142V5h.5a1 1 0 1 0 0-2H9Zm2.5 2h1v4.426a1 1 0 0 0 .152.53L18.014 18.54A.5.5 0 0 1 17.59 19H6.41a.5.5 0 0 1-.424-.76l5.362-8.584a1 1 0 0 0 .152-.53V5Z"
                    />
                </svg>
            ),
        },
        {
            id: 'help',
            label: t('settings.help', 'Help'),
            route: '/support',
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="20" height="20">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M12 4a8 8 0 1 0 0 16 8 8 0 0 0 0-16ZM2 12C2 6.477 6.477 2 12 2s10 4.477 10 10-4.477 10-10 10S2 17.523 2 12Zm7.5-1.5a2.5 2.5 0 0 1 4.95-.5c.148.742-.243 1.384-1.028 1.849-.626.37-.922.735-.922 1.401a1 1 0 1 1-2 0c0-1.418.742-2.29 1.678-2.845.324-.192.426-.344.402-.465A.5.5 0 0 0 12 9.5a.5.5 0 0 0-.5.5 1 1 0 1 1-2 0v.5Zm2.5 6.75a1.25 1.25 0 1 0 0-2.5 1.25 1.25 0 0 0 0 2.5Z"
                    />
                </svg>
            ),
        },
        {
            id: 'about',
            label: t('settings.about', 'About'),
            route: '/settings/about',
            icon: (
                <svg fill="none" viewBox="0 0 24 24" width="20" height="20">
                    <path
                        fill="currentColor"
                        fillRule="evenodd"
                        clipRule="evenodd"
                        d="M5 4a3 3 0 0 0-3 3v8a3 3 0 0 0 3 3h1v2a1 1 0 0 0 1.555.832L11.8 18H19a3 3 0 0 0 3-3V7a3 3 0 0 0-3-3H5Zm-1 3a1 1 0 0 1 1-1h14a1 1 0 0 1 1 1v8a1 1 0 0 1-1 1h-7.5a1 1 0 0 0-.555.168L8 18.132V17a1 1 0 0 0-1-1H5a1 1 0 0 1-1-1V7Zm8 1.5a1 1 0 1 0 0 2 1 1 0 0 0 0-2Zm-1 3.5a1 1 0 1 1 2 0v3a1 1 0 1 1-2 0v-3Z"
                    />
                </svg>
            ),
        },
    ];

    return (
        <div className="min-h-screen border-r border-[#DCE2EA] dark:border-dark-border bg-white dark:bg-dark-bg">
            {/* Sticky Header matching Bluesky settings chrome */}
            <div className="sticky top-0 z-10 bg-white dark:bg-dark-bg border-b border-[#DCE2EA] dark:border-dark-border px-5 py-1 min-h-[52px] flex items-center gap-2">
                <div className="w-[33px] flex items-center">
                    <button
                        type="button"
                        aria-label="Go back"
                        onClick={() => navigate(-1)}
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
                    {t('settings.title', 'Settings')}
                </h1>
            </div>

            {/* Profile Summary Header */}
            <div className="flex flex-col items-center pt-5 pb-3 px-5">
                <Avatar
                    src={user?.avatar}
                    alt={user?.displayName || user?.handle || ''}
                    size="2xl"
                    className="mb-3"
                />
                <h2 className="text-[22px] leading-[26px] font-bold text-black dark:text-dark-text tracking-tight text-center">
                    {user?.displayName || user?.handle}
                </h2>
                <p className="text-[#405168] dark:text-dark-text-secondary text-[14px] leading-[18px] mt-0.5">
                    @{user?.handle}
                </p>
            </div>

            {/* Switch Account Section */}
            <SwitchAccountSection />

            {/* Settings Navigation List */}
            <div className="flex flex-col py-2">
                {settingsItems.map((item) => (
                    <button
                        key={item.id}
                        type="button"
                        onClick={() => navigate(item.route)}
                        className="w-full flex items-center justify-between px-5 py-2 min-h-[48px] hover:bg-[#F9FAFB] dark:hover:bg-dark-surface/50 transition-colors text-left"
                    >
                        <div className="flex items-center gap-3.5 text-black dark:text-dark-text overflow-hidden">
                            <span className="flex items-center justify-center w-5 h-5 shrink-0">{item.icon}</span>
                            <span className="text-[15px] leading-[20px] tracking-[0.25px] font-normal truncate">
                                {item.label}
                            </span>
                        </div>
                        <SettingsChevronIcon />
                    </button>
                ))}
            </div>

            {/* Sign out */}
            <div className="border-t border-[#DCE2EA] dark:border-dark-border mt-1 px-5 py-4 pb-10">
                <button
                    type="button"
                    onClick={() => setShowLogoutConfirm(true)}
                    className="text-[15px] leading-[20px] tracking-[0.25px] font-normal text-red-500 hover:underline"
                >
                    {t('settings.logout', 'Log out')}
                </button>
            </div>

            <ConfirmModal
                isOpen={showLogoutConfirm}
                onClose={() => setShowLogoutConfirm(false)}
                onConfirm={handleConfirmLogout}
                title={t('auth.logout_confirm_title', 'Sign out?')}
                message={t('auth.logout_confirm_message', 'You will be signed out of all your accounts.')}
                confirmLabel={t('auth.logout_confirm_btn', 'Sign out')}
                variant="danger"
            />
        </div>
    );
};

export default SettingsPage;
