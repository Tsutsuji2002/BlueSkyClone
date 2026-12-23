import React, { useState, useRef, useEffect } from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { FiUserPlus, FiMoreHorizontal, FiUserMinus } from 'react-icons/fi';
import { useAppSelector } from '../../hooks/useAppSelector';
import { useAppDispatch } from '../../hooks/useAppDispatch';
import { useSwitchAccountMutation } from '../../redux/api/authApi';
import { setAuth, removeSavedAccount, setSessionExpired } from '../../redux/slices/authSlice';
import { RootState } from '../../redux/store';
import Avatar from '../common/Avatar';
import { toast } from 'react-hot-toast';

const SwitchAccountSection: React.FC = () => {
    const { t } = useTranslation();
    const navigate = useNavigate();
    const dispatch = useAppDispatch();
    const [isExpanded, setIsExpanded] = useState(false);
    const [menuOpenFor, setMenuOpenFor] = useState<string | null>(null);
    const menuRef = useRef<HTMLDivElement>(null);
    
    const user = useAppSelector((state: RootState) => state.auth.user);
    const savedAccounts = useAppSelector((state: RootState) => state.auth.savedAccounts);
    const [switchAccount, { isLoading }] = useSwitchAccountMutation();

    useEffect(() => {
        const handleClickOutside = (event: MouseEvent) => {
            if (menuRef.current && !menuRef.current.contains(event.target as Node)) {
                setMenuOpenFor(null);
            }
        };
        document.addEventListener('mousedown', handleClickOutside);
        return () => document.removeEventListener('mousedown', handleClickOutside);
    }, []);

    const handleSwitch = async (account: any) => {
        if (account.did === user?.did) return;
        if (!account.refreshToken) {
            // Account has no token (manually logged out) → go to login
            navigate('/login', { state: { prefillHandle: account.handle } });
            return;
        }

        try {
            const result = await switchAccount({ refreshToken: account.refreshToken }).unwrap();
            dispatch(setAuth(result));
            toast.success(t('settings.switched_to', 'Switched to @{{handle}}', { handle: account.handle }));
            setIsExpanded(false);
        } catch (err: any) {
            const status = err?.status || err?.originalStatus;
            if (status === 401) {
                // Token expired (7-day grace) → clear it and navigate to re-login
                dispatch(setSessionExpired(account.did));
                navigate('/login', { state: { prefillHandle: account.handle } });
            } else {
                toast.error(err.data?.message || t('settings.switch_failed', 'Failed to switch account'));
            }
        }
    };

    const handleRemove = (e: React.MouseEvent, did: string) => {
        e.stopPropagation();
        dispatch(removeSavedAccount(did));
        toast.success(t('settings.account_removed', 'Account removed'));
        setMenuOpenFor(null);
    };

    const otherAccounts = savedAccounts.filter(acc => acc.did !== user?.did);
    const previewAccounts = otherAccounts.slice(0, 2);

    return (
        <div className="border-t border-b border-[#DCE2EA] dark:border-dark-border">
            <button
                type="button"
                onClick={() => setIsExpanded(!isExpanded)}
                className="w-full flex items-center justify-between px-5 py-2 min-h-[48px] hover:bg-[#F9FAFB] dark:hover:bg-dark-surface/50 transition-colors"
                disabled={isLoading}
            >
                <div className="flex items-center gap-3.5">
                    <svg fill="none" viewBox="0 0 24 24" width="20" height="20" className="text-black dark:text-dark-text shrink-0">
                        <path
                            fill="currentColor"
                            fillRule="evenodd"
                            clipRule="evenodd"
                            d="M8 5a2 2 0 1 0 0 4 2 2 0 0 0 0-4ZM4 7a4 4 0 1 1 8 0 4 4 0 0 1-8 0Zm13-1a1.5 1.5 0 1 0 0 3 1.5 1.5 0 0 0 0-3Zm-3.5 1.5a3.5 3.5 0 1 1 7 0 3.5 3.5 0 0 1-7 0Zm5.826 7.376c-.919-.779-2.052-1.03-3.1-.787a1 1 0 0 1-.451-1.949c1.671-.386 3.45.028 4.844 1.211 1.397 1.185 2.348 3.084 2.524 5.579a1 1 0 0 1-.997 1.07H18a1 1 0 1 1 0-2h3.007c-.29-1.47-.935-2.49-1.681-3.124ZM3.126 19h9.747c-.61-3.495-2.867-5-4.873-5s-4.263 1.505-4.873 5ZM8 12c3.47 0 6.64 2.857 6.998 7.93A1 1 0 0 1 14 21H2a1 1 0 0 1-.998-1.07C1.36 14.857 4.53 12 8 12Z"
                        />
                    </svg>
                    <span className="text-[15px] leading-[20px] tracking-[0.25px] font-normal text-black dark:text-dark-text">
                        {t('settings.switch_account', 'Switch account')}
                    </span>
                </div>
                <div className="flex items-center gap-2">
                    {isLoading && (
                        <div className="w-4 h-4 border-2 border-primary-500 border-t-transparent rounded-full animate-spin" />
                    )}
                    <div className="flex items-center -space-x-2">
                        {previewAccounts.length > 0 ? (
                            previewAccounts.map((acc) => (
                                acc.avatar ? (
                                    <Avatar
                                        key={acc.did}
                                        src={acc.avatar}
                                        alt={acc.displayName || acc.handle}
                                        size="xs"
                                        className="w-6 h-6 ring-2 ring-white dark:ring-dark-bg"
                                    />
                                ) : (
                                    <div
                                        key={acc.did}
                                        className="w-6 h-6 rounded-full bg-blue-500 text-white text-[10px] font-bold flex items-center justify-center ring-2 ring-white dark:ring-dark-bg"
                                    >
                                        {(acc.displayName || acc.handle || '?').charAt(0).toUpperCase()}
                                    </div>
                                )
                            ))
                        ) : (
                            <div className="w-6 h-6 bg-[#006AFF] rounded-full flex items-center justify-center ring-2 ring-white dark:ring-dark-bg">
                                <span className="text-[11px] text-white font-bold">@</span>
                            </div>
                        )}
                    </div>
                </div>
            </button>

            {/* Collapsible Account List - White Background like Pic 4 */}
            {isExpanded && (
                <div className="bg-gray-50/30 dark:bg-dark-bg/30 pb-2 border-t border-gray-100 dark:border-dark-border">
                    {savedAccounts.filter(acc => acc.did !== user?.did).map((account) => (
                        <div key={account.did} className="relative">
                            <button
                                onClick={() => handleSwitch(account)}
                                className="w-full flex items-center justify-between px-4 py-4 hover:bg-gray-100 dark:hover:bg-dark-surface transition-colors text-left"
                                disabled={isLoading}
                            >
                                <div className="flex items-center gap-3 overflow-hidden">
                                    {/* Use actual avatar from saved account */}
                                    <Avatar
                                        src={account.avatar}
                                        alt={account.displayName || account.handle}
                                        size="sm"
                                        className="flex-shrink-0"
                                    />
                                    <div className="flex flex-col min-w-0">
                                        <span className="text-[15px] font-normal text-gray-900 dark:text-dark-text truncate">
                                            @{account.handle}
                                        </span>
                                    </div>
                                </div>
                                
                                <button
                                    onClick={(e) => {
                                        e.stopPropagation();
                                        setMenuOpenFor(menuOpenFor === account.did ? null : account.did);
                                    }}
                                    className="p-2 hover:bg-gray-200 dark:hover:bg-dark-surface-hover rounded-full transition-colors text-gray-500"
                                >
                                    <FiMoreHorizontal size={20} />
                                </button>
                            </button>

                            {/* Remove Menu */}
                            {menuOpenFor === account.did && (
                                <div 
                                    ref={menuRef}
                                    className="absolute right-4 top-14 z-50 bg-white dark:bg-dark-surface shadow-2xl rounded-xl border border-gray-100 dark:border-dark-border py-1 min-w-[200px]"
                                >
                                    <button
                                        onClick={(e) => handleRemove(e, account.did)}
                                        className="w-full flex items-center gap-3 px-4 py-4 text-red-500 hover:bg-gray-50 dark:hover:bg-dark-bg transition-colors"
                                    >
                                        <FiUserMinus size={18} />
                                        <span className="text-[15px] font-medium">{t('settings.remove_account')}</span>
                                    </button>
                                </div>
                            )}
                        </div>
                    ))}

                    {/* Add Another Account - Styled to match Pic 4 */}
                    <button
                        onClick={() => navigate('/auth/login')}
                        className="w-full flex items-center gap-3 px-4 py-4 hover:bg-gray-100 dark:hover:bg-dark-surface transition-colors"
                        disabled={isLoading}
                    >
                        <div className="w-8 h-8 flex items-center justify-center">
                            <FiUserPlus size={22} className="text-gray-900 dark:text-dark-text" />
                        </div>
                        <span className="text-[15px] font-normal text-gray-900 dark:text-dark-text">
                            {t('settings.add_another_account')}
                        </span>
                    </button>
                </div>
            )}
        </div>
    );
};

export default SwitchAccountSection;
