import React from 'react';
import { useNavigate } from 'react-router-dom';
import { StarterPackView } from '../../redux/api/starterPackApi';

interface StarterPackCardProps {
    starterPack: StarterPackView;
    onSelect?: (pack: StarterPackView) => void;
    variant?: 'card' | 'row';
}

export function buildStarterPackUrl(starterPack: StarterPackView): string {
    const uri = starterPack.uri || '';
    const match = uri.match(/^at:\/\/([^/]+)\/app\.bsky\.graph\.starterpack\/([^/?#]+)/);
    const rkey = match?.[2];
    const actor = starterPack.creator?.handle || match?.[1];

    if (actor && rkey) {
        return `/starter-pack/${encodeURIComponent(actor)}/${encodeURIComponent(rkey)}`;
    }
    return `/starter-pack?uri=${encodeURIComponent(uri)}`;
}

export const StarterPackCard: React.FC<StarterPackCardProps> = ({ starterPack, onSelect, variant = 'card' }) => {
    const navigate = useNavigate();
    const { record, creator, listItemsSample, list, itemCount, joinedAllTimeCount, joinedWeekCount } = starterPack;

    const memberCount = itemCount ?? list?.listItemCount ?? listItemsSample?.length ?? 0;
    const avatars = (listItemsSample || [])
        .map(item => item.subject?.avatar)
        .filter((url): url is string => Boolean(url))
        .slice(0, 5);

    const handleClick = () => {
        if (onSelect) {
            onSelect(starterPack);
        } else {
            navigate(buildStarterPackUrl(starterPack));
        }
    };

    const gradientId = React.useId().replace(/:/g, '');

    if (variant === 'row') {
        return (
            <div
                onClick={handleClick}
                className="group flex flex-col gap-2 px-4 py-3.5 border-b border-gray-100 dark:border-dark-border hover:bg-gray-50/70 dark:hover:bg-dark-surface/40 transition-colors cursor-pointer"
            >
                <div className="flex items-start gap-2.5">
                    <div className="w-[42px] h-[42px] flex-shrink-0 flex items-center justify-center">
                        <svg fill="none" width="40" height="40" viewBox="0 0 24 24">
                            <defs>
                                <linearGradient x1="0" y1="0" x2="100%" y2="0" gradientTransform="rotate(45)" id={`sp_${gradientId}`}>
                                    <stop offset="0" stopColor="#0A7AFF" />
                                    <stop offset="1" stopColor="#59B9FF" />
                                </linearGradient>
                            </defs>
                            <path fill={`url(#sp_${gradientId})`} fillRule="evenodd" clipRule="evenodd" d="M11.26 5.227 5.02 6.899c-.734.197-1.17.95-.973 1.685l1.672 6.24c.197.734.951 1.17 1.685.973l6.24-1.672c.734-.197 1.17-.951.973-1.685L12.945 6.2a1.375 1.375 0 0 0-1.685-.973Zm-6.566.459a2.632 2.632 0 0 0-1.86 3.223l1.672 6.24a2.632 2.632 0 0 0 3.223 1.861l6.24-1.672a2.631 2.631 0 0 0 1.861-3.223l-1.672-6.24a2.632 2.632 0 0 0-3.223-1.861l-6.24 1.672Z" />
                            <path fill={`url(#sp_${gradientId})`} fillRule="evenodd" clipRule="evenodd" d="M15.138 18.411a4.606 4.606 0 1 0 0-9.211 4.606 4.606 0 0 0 0 9.211Zm0 1.257a5.862 5.862 0 1 0 0-11.724 5.862 5.862 0 0 0 0 11.724Z" />
                        </svg>
                    </div>
                    <div className="flex-1 min-w-0">
                        <h3 className="text-[15px] leading-[20px] font-semibold text-gray-900 dark:text-white truncate group-hover:underline">
                            {record?.name || 'Starter Pack'}
                        </h3>
                        {creator && (
                            <p className="text-[13.1px] leading-[17px] text-[#405168] dark:text-dark-text-secondary truncate">
                                Starter pack by @{creator.handle}
                            </p>
                        )}
                    </div>
                </div>

                {record?.description && (
                    <p className="text-[14px] leading-[19px] text-gray-800 dark:text-dark-text line-clamp-3 whitespace-pre-line">
                        {record.description}
                    </p>
                )}

                <div className="flex items-center justify-between pt-0.5 text-[12.5px] text-[#405168] dark:text-dark-text-secondary">
                    <div className="flex items-center gap-2 min-w-0">
                        {avatars.length > 0 && (
                            <div className="flex items-center -space-x-1.5 overflow-hidden">
                                {avatars.map((avatarUrl, idx) => (
                                    <img
                                        key={idx}
                                        src={avatarUrl}
                                        alt=""
                                        className="inline-block h-6 w-6 rounded-full ring-2 ring-white dark:ring-dark-bg object-cover"
                                    />
                                ))}
                            </div>
                        )}
                        {memberCount > 0 && (
                            <span className="truncate">
                                {memberCount} {memberCount === 1 ? 'person' : 'people'}
                            </span>
                        )}
                    </div>
                    {(joinedWeekCount || joinedAllTimeCount) ? (
                        <span className="shrink-0 font-medium">
                            {joinedWeekCount
                                ? `${joinedWeekCount} joined this week`
                                : `${joinedAllTimeCount} joined`}
                        </span>
                    ) : null}
                </div>
            </div>
        );
    }

    return (
        <div
            onClick={handleClick}
            className="group relative flex flex-col justify-between p-4 rounded-xl border border-gray-200 dark:border-gray-800 bg-white dark:bg-gray-900/60 hover:bg-gray-50 dark:hover:bg-gray-800/60 transition-all duration-200 cursor-pointer shadow-sm hover:shadow-md"
        >
            {/* Top Bar: Icon & Creator */}
            <div className="flex items-start justify-between gap-3 mb-3">
                <div className="flex items-center gap-3 min-w-0">
                    <div className="w-10 h-10 rounded-lg bg-blue-500/10 dark:bg-blue-400/20 flex items-center justify-center flex-shrink-0">
                        <svg fill="none" width="28" height="28" viewBox="0 0 24 24">
                            <defs>
                                <linearGradient x1="0" y1="0" x2="100%" y2="0" gradientTransform="rotate(45)" id={`sp_card_${gradientId}`}>
                                    <stop offset="0" stopColor="#0A7AFF" />
                                    <stop offset="1" stopColor="#59B9FF" />
                                </linearGradient>
                            </defs>
                            <path fill={`url(#sp_card_${gradientId})`} fillRule="evenodd" clipRule="evenodd" d="M11.26 5.227 5.02 6.899c-.734.197-1.17.95-.973 1.685l1.672 6.24c.197.734.951 1.17 1.685.973l6.24-1.672c.734-.197 1.17-.951.973-1.685L12.945 6.2a1.375 1.375 0 0 0-1.685-.973Zm-6.566.459a2.632 2.632 0 0 0-1.86 3.223l1.672 6.24a2.632 2.632 0 0 0 3.223 1.861l6.24-1.672a2.631 2.631 0 0 0 1.861-3.223l-1.672-6.24a2.632 2.632 0 0 0-3.223-1.861l-6.24 1.672Z" />
                            <path fill={`url(#sp_card_${gradientId})`} fillRule="evenodd" clipRule="evenodd" d="M15.138 18.411a4.606 4.606 0 1 0 0-9.211 4.606 4.606 0 0 0 0 9.211Zm0 1.257a5.862 5.862 0 1 0 0-11.724 5.862 5.862 0 0 0 0 11.724Z" />
                        </svg>
                    </div>
                    <div className="min-w-0">
                        <h3 className="text-base font-bold text-gray-900 dark:text-white truncate group-hover:text-blue-500 transition-colors">
                            {record?.name || 'Starter Pack'}
                        </h3>
                        {creator && (
                            <p className="text-xs text-gray-500 dark:text-gray-400 truncate">
                                By {creator.displayName || `@${creator.handle}`}
                            </p>
                        )}
                    </div>
                </div>
            </div>

            {/* Description */}
            {record?.description && (
                <p className="text-sm text-gray-600 dark:text-gray-300 line-clamp-2 mb-4 leading-relaxed">
                    {record.description}
                </p>
            )}

            {/* Footer: Member Avatars Stack & Count */}
            <div className="flex items-center justify-between pt-3 border-t border-gray-100 dark:border-gray-800 text-xs text-gray-500 dark:text-gray-400">
                <div className="flex items-center -space-x-2 overflow-hidden py-1">
                    {avatars.length > 0 ? (
                        avatars.map((avatarUrl, idx) => (
                            <img
                                key={idx}
                                src={avatarUrl}
                                alt="Member Avatar"
                                className="inline-block h-7 w-7 rounded-full ring-2 ring-white dark:ring-gray-900 object-cover"
                            />
                        ))
                    ) : (
                        <span className="text-xs text-gray-400 italic">No member preview</span>
                    )}
                </div>

                <div className="flex items-center gap-1 font-medium bg-gray-100 dark:bg-gray-800 px-2.5 py-1 rounded-full text-gray-700 dark:text-gray-300">
                    <span>{memberCount} {memberCount === 1 ? 'person' : 'people'}</span>
                    {joinedAllTimeCount ? (
                        <span className="text-gray-400 dark:text-gray-500">· {joinedAllTimeCount} joined</span>
                    ) : null}
                </div>
            </div>
        </div>
    );
};

export default StarterPackCard;
