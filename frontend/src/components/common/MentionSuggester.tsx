import React, { useEffect, useRef } from 'react';
import Avatar from '../common/Avatar';
import { User } from '../../types';
import { cn } from '../../utils/classNames';

interface MentionSuggesterProps {
    users: User[];
    onSelect: (user: User) => void;
    isLoading: boolean;
    activeIndex?: number;
    onHoverIndex?: (index: number) => void;
}

const MentionSuggester: React.FC<MentionSuggesterProps> = ({
    users,
    onSelect,
    isLoading,
    activeIndex = -1,
    onHoverIndex,
}) => {
    const itemRefs = useRef<(HTMLButtonElement | null)[]>([]);

    useEffect(() => {
        if (activeIndex >= 0 && itemRefs.current[activeIndex]) {
            itemRefs.current[activeIndex]?.scrollIntoView({ block: 'nearest' });
        }
    }, [activeIndex]);

    if (isLoading && users.length === 0) {
        return (
            <div className="mt-2 bg-white dark:bg-dark-surface border border-gray-200 dark:border-dark-border rounded-xl shadow-2xl p-3 animate-pulse z-[100]">
                <div className="flex items-center gap-3 mb-2">
                    <div className="w-9 h-9 rounded-full bg-gray-200 dark:bg-dark-border" />
                    <div className="flex-1">
                        <div className="h-3.5 bg-gray-200 dark:bg-dark-border rounded w-24 mb-1.5" />
                        <div className="h-2.5 bg-gray-200 dark:bg-dark-border rounded w-32" />
                    </div>
                </div>
                <div className="flex items-center gap-3">
                    <div className="w-9 h-9 rounded-full bg-gray-200 dark:bg-dark-border" />
                    <div className="flex-1">
                        <div className="h-3.5 bg-gray-200 dark:bg-dark-border rounded w-20 mb-1.5" />
                        <div className="h-2.5 bg-gray-200 dark:bg-dark-border rounded w-28" />
                    </div>
                </div>
            </div>
        );
    }

    if (users.length === 0) return null;

    return (
        <div className="mt-2 bg-white dark:bg-dark-surface border border-gray-200 dark:border-dark-border rounded-xl shadow-2xl overflow-hidden z-[100]">
            <div className="max-h-64 overflow-y-auto" role="listbox" aria-label="Mention suggestions">
                {users.map((user, idx) => {
                    const isActive = idx === activeIndex;
                    return (
                        <button
                            key={user.id}
                            ref={(el) => { itemRefs.current[idx] = el; }}
                            type="button"
                            role="option"
                            aria-selected={isActive}
                            onMouseEnter={() => onHoverIndex?.(idx)}
                            onClick={(e) => {
                                e.preventDefault();
                                e.stopPropagation();
                                onSelect(user);
                            }}
                            className={cn(
                                'w-full flex items-center gap-3 px-4 py-3 transition-colors text-left group border-b border-gray-100 dark:border-dark-border last:border-0',
                                isActive
                                    ? 'bg-primary-50 dark:bg-primary-900/20'
                                    : 'hover:bg-primary-50 dark:hover:bg-primary-900/20'
                            )}
                        >
                            <Avatar src={user.avatar || user.avatarUrl} alt={user.displayName || user.username} size="sm" />
                            <div className="flex-1 min-w-0">
                                <div className={cn(
                                    'font-bold text-[14px] truncate transition-colors',
                                    isActive
                                        ? 'text-primary-600 dark:text-primary-400'
                                        : 'text-gray-900 dark:text-dark-text group-hover:text-primary-600 dark:group-hover:text-primary-400'
                                )}>
                                    {user.displayName || user.username}
                                </div>
                                <div className="text-[12px] text-gray-500 dark:text-dark-text-secondary truncate">
                                    @{user.handle || user.username}
                                </div>
                            </div>
                        </button>
                    );
                })}
            </div>
        </div>
    );
};

export default MentionSuggester;
