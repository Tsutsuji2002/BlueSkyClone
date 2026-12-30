import React, { useState, useEffect, useRef, useCallback, useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { FiSearch, FiX, FiPlus } from 'react-icons/fi';
import { useLocation, useNavigate } from 'react-router-dom';
import { useAppSelector } from '../../hooks/useAppSelector';
import { RootState } from '../../redux/store';
import api from '../../utils/api';
import Avatar from '../common/Avatar';
import UserHoverCard from '../common/UserHoverCard';
import LoadingIndicator from '../common/LoadingIndicator';
import { BsPatchCheckFill, BsSoundwave } from 'react-icons/bs';

import TrendingSection from './TrendingSection';
import OnboardingCard from './OnboardingCard';
import { feedActionKey, getFeedRoute } from '../../utils/feedKeys';
import { cn } from '../../utils/classNames';
import { useAppDispatch } from '../../hooks/useAppDispatch';
import { fetchSubscribedFeeds } from '../../redux/slices/feedsSlice';

const RightSidebar: React.FC = () => {
    const { t } = useTranslation();
    const navigate = useNavigate();
    const location = useLocation();
    const isExplorePage = location.pathname === '/explore' || location.pathname === '/search';
    const [searchQuery, setSearchQuery] = useState('');
    const [results, setResults] = useState<any[]>([]);
    const [loading, setLoading] = useState(false);
    const [showResults, setShowResults] = useState(false);
    const [activeIndex, setActiveIndex] = useState(-1);
    const [isSearchFocused, setIsSearchFocused] = useState(false);
    const searchRef = useRef<HTMLDivElement>(null);
    const inputRef = useRef<HTMLInputElement>(null);
    const resultItemRefs = useRef<(HTMLButtonElement | null)[]>([]);

    const { user, isAuthenticated } = useAppSelector((state: RootState) => state.auth);
    const dispatch = useAppDispatch();

    // Memoize support link to avoid recalculation
    const supportLink = useMemo(() => {
        if (!user) return '/support';
        return `/support?email=${encodeURIComponent(`${user.username}@gmail.com`)}&username=${encodeURIComponent(user.handle)}`;
    }, [user]);

    // Optimized search with useCallback
    const handleSearch = useCallback(async (query: string) => {
        if (!query.trim()) {
            setResults([]);
            setLoading(false);
            return;
        }

        setLoading(true);
        try {
            if (query.startsWith('@')) {
                const userQuery = query.slice(1);
                if (userQuery.length > 0) {
                    const response = await api.search.users(userQuery);
                    setResults((response.data || []).map((u: any) => ({ ...u, _type: 'user' })));
                } else {
                    setResults([]);
                }
            } else {
                const [usersRes, feedsRes] = await Promise.all([
                    api.search.users(query, 0, 5),
                    api.search.feeds(query, 0, 5)
                ]);

                const combined = [
                    ...(usersRes.data || []).map((u: any) => ({ ...u, _type: 'user' })),
                    ...(feedsRes.data || []).map((f: any) => ({ ...f, _type: 'feed' }))
                ];
                setResults(combined);
            }
        } catch (error) {
            console.error('Search failed:', error);
            setResults([]);
        } finally {
            setLoading(false);
        }
    }, []);

    // Debounced search with proper cleanup
    useEffect(() => {
        const timer = setTimeout(() => {
            if (searchQuery.trim()) {
                handleSearch(searchQuery);
            } else {
                setResults([]);
            }
        }, 300);

        return () => clearTimeout(timer);
    }, [searchQuery, handleSearch]);

    // Click outside handler with useCallback
    useEffect(() => {
        const handleClickOutside = (event: MouseEvent) => {
            if (searchRef.current && !searchRef.current.contains(event.target as Node)) {
                setShowResults(false);
            }
        };

        document.addEventListener('mousedown', handleClickOutside);
        return () => document.removeEventListener('mousedown', handleClickOutside);
    }, []);

    // Reset keyboard highlight whenever results or query change
    useEffect(() => {
        setActiveIndex(-1);
    }, [searchQuery, results]);

    // Auto-scroll active search result into view
    useEffect(() => {
        if (activeIndex >= 0 && resultItemRefs.current[activeIndex]) {
            resultItemRefs.current[activeIndex]?.scrollIntoView({ block: 'nearest' });
        }
    }, [activeIndex]);

    // Global '/' shortcut to jump straight to search
    useEffect(() => {
        const handleGlobalKeyDown = (e: KeyboardEvent) => {
            if (e.key !== '/' || e.ctrlKey || e.metaKey || e.altKey) return;

            const target = (e.target as HTMLElement | null) || (document.activeElement as HTMLElement | null);
            const tag = target?.tagName?.toLowerCase();
            if (
                tag === 'input' ||
                tag === 'textarea' ||
                tag === 'select' ||
                target?.isContentEditable
            ) {
                return;
            }

            if (inputRef.current && inputRef.current.offsetParent !== null) {
                e.preventDefault();
                inputRef.current.focus();
                inputRef.current.select();
                setShowResults(true);
                return;
            }

            // Fallback for narrow viewports where RightSidebar is hidden
            const pageInputs = Array.from(
                document.querySelectorAll<HTMLInputElement>('input[data-search-input="true"]')
            );
            const visibleInput = pageInputs.find((el) => el.offsetParent !== null);
            if (visibleInput) {
                e.preventDefault();
                visibleInput.focus();
                visibleInput.select();
            }
        };

        window.addEventListener('keydown', handleGlobalKeyDown);
        return () => window.removeEventListener('keydown', handleGlobalKeyDown);
    }, []);

    // Memoized result click handler
    const handleResultClick = useCallback((result: any) => {
        if (result._type === 'feed') {
            navigate(getFeedRoute(result));
        } else {
            navigate(`/profile/${result.handle}`);
        }
        setSearchQuery('');
        setShowResults(false);
        setActiveIndex(-1);
    }, [navigate]);

    // Memoized keyboard handler
    const handleKeyDown = useCallback((e: React.KeyboardEvent<HTMLInputElement>) => {
        if (e.key === 'Escape') {
            e.preventDefault();
            setShowResults(false);
            setActiveIndex(-1);
            inputRef.current?.blur();
            return;
        }

        if (e.key === 'ArrowDown') {
            if (!showResults) setShowResults(true);
            if (results.length > 0) {
                e.preventDefault();
                setActiveIndex((prev) => (prev < results.length - 1 ? prev + 1 : -1));
            }
            return;
        }

        if (e.key === 'ArrowUp') {
            if (results.length > 0) {
                e.preventDefault();
                setActiveIndex((prev) => (prev > -1 ? prev - 1 : results.length - 1));
            }
            return;
        }

        if (e.key === 'Enter') {
            if (showResults && activeIndex >= 0 && results[activeIndex]) {
                e.preventDefault();
                handleResultClick(results[activeIndex]);
                return;
            }
            if (searchQuery.trim()) {
                navigate(`/search?q=${encodeURIComponent(searchQuery)}`);
                setShowResults(false);
                setActiveIndex(-1);
            }
        }
    }, [searchQuery, navigate, showResults, results, activeIndex, handleResultClick]);

    const { feeds, subscribedFeeds, pinnedFeedIds, isLoading: feedsLoading } = useAppSelector((state: RootState) => state.feeds);

    // Initial fetch for feeds if empty
    useEffect(() => {
        if (isAuthenticated && feeds.length === 0 && subscribedFeeds.length === 0 && !feedsLoading) {
            dispatch(fetchSubscribedFeeds());
        }
    }, [isAuthenticated, dispatch, feeds.length, subscribedFeeds.length, feedsLoading]);

    // Background synchronization for cross-device updates
    useEffect(() => {
        if (!isAuthenticated) return;
        
        const interval = setInterval(() => {
            dispatch(fetchSubscribedFeeds({ bypassThrottle: true }));
        }, 30000); // 30 seconds

        return () => clearInterval(interval);
    }, [isAuthenticated, dispatch]);

    // Memoized pinned feeds calculation
    const pinnedFeeds = useMemo(() => {
        if (!isAuthenticated) {
            return [
                { id: 'discover', uri: 'discover', name: 'Discover', isPinned: true },
                { id: 'hot', uri: 'hot', name: 'Hot', isPinned: true },
                { id: 'science', uri: 'science', name: 'Science', isPinned: true }
            ];
        }
        const allFeeds = [...feeds, ...subscribedFeeds];
        return pinnedFeedIds
            .map(id => {
                // Special case for built-in feeds if they are in pinnedFeedIds but not in the lists
                if (id === 'following') {
                    return { id: 'following', uri: 'following', name: 'Following', isPinned: true };
                }
                return allFeeds.find(f => feedActionKey(f) === id || f.id === id || f.uri === id);
            })
            .filter(Boolean)
            .slice(0, 10);
    }, [feeds, subscribedFeeds, pinnedFeedIds, t, isAuthenticated]);

    // Memoized feed click handler
    const handleFeedClick = useCallback((feed: any) => {
        if (feedActionKey(feed) === 'following') {
            navigate('/');
        } else {
            navigate(getFeedRoute(feed));
        }
    }, [navigate]);

    // Memoized clear search handler
    const clearSearch = useCallback(() => {
        setSearchQuery('');
        setResults([]);
        setShowResults(false);
    }, []);

    // Memoized search results rendering
    const searchResultsContent = useMemo(() => {
        if (loading) {
            return (
                <div className="p-8 flex justify-center">
                    <LoadingIndicator size="md" />
                </div>
            );
        }

        if (results.length > 0) {
            return (
                <div className="py-2" role="listbox" aria-label="Search suggestions">
                    {results.map((result, idx) => {
                        const isActive = idx === activeIndex;
                        return (
                        <button
                            key={result.id}
                            ref={(el) => { resultItemRefs.current[idx] = el; }}
                            role="option"
                            aria-selected={isActive}
                            onMouseEnter={() => setActiveIndex(idx)}
                            onClick={() => handleResultClick(result)}
                            className={cn(
                                "w-full flex items-center gap-3 px-4 py-3 transition-colors text-left",
                                isActive
                                    ? "bg-[#EFF2F6] dark:bg-dark-surface"
                                    : "hover:bg-gray-50 dark:hover:bg-dark-surface"
                            )}
                        >
                            {result._type === 'feed' ? (
                                <div className="w-10 h-10 rounded-lg bg-primary-100 dark:bg-primary-900/30 flex items-center justify-center text-primary-600 dark:text-primary-400 font-bold text-xl">
                                    {result.avatarUrl || result.avatar ? (
                                        <img src={result.avatarUrl || result.avatar} alt="" className="w-full h-full rounded-lg object-cover" />
                                    ) : (
                                        result.name?.[0] || 'F'
                                    )}
                                </div>
                            ) : (
                                <UserHoverCard user={result}>
                                    <div onClick={(e) => { e.stopPropagation(); handleResultClick(result); }}>
                                        <Avatar
                                            src={result.avatarUrl || result.avatar}
                                            alt={result.displayName}
                                            size="md"
                                        />
                                    </div>
                                </UserHoverCard>
                            )}

                            <div className="flex-1 min-w-0">
                                <p className="font-bold text-gray-900 dark:text-dark-text truncate flex items-center gap-0.5">
                                    {result._type === 'feed' ? result.name : (
                                        <UserHoverCard user={result}>
                                            <span>{result.displayName}</span>
                                        </UserHoverCard>
                                    )}
                                    {result.isVerified && (
                                        <BsPatchCheckFill className="text-blue-500 flex-shrink-0" size={13} />
                                    )}
                                </p>
                                <p className="text-[14px] text-gray-500 dark:text-dark-text-secondary truncate">
                                    {result._type === 'feed' ? (
                                        <>Feed · @{result.handle}</>
                                    ) : (
                                        <>@{result.handle}</>
                                    )}
                                </p>
                            </div>
                        </button>
                        );
                    })}
                </div>
            );
        }

        if (searchQuery.trim()) {
            return (
                <div className="p-8 text-center text-gray-500 dark:text-dark-text-secondary cursor-pointer hover:bg-gray-50 dark:hover:bg-dark-surface"
                    onClick={() => navigate(`/search?q=${encodeURIComponent(searchQuery)}`)}>
                    <p className="font-medium text-primary-500">{t('search.goto_search', { query: searchQuery })}</p>
                </div>
            );
        }

        return null;
    }, [loading, results, searchQuery, handleResultClick, navigate, t, activeIndex]);
    return (
        <div className={cn(
            "flex flex-col gap-[16px] w-full h-screen sticky top-0 overflow-y-auto no-scrollbar",
            !isAuthenticated ? "pt-[20px] pb-[20px] pl-[28px] pr-[2px]" : "py-5 px-3"
        )}>
            {/* Search Bar Container */}
            <div className="relative w-full group" ref={searchRef}>
                <div className="flex flex-row items-center relative w-full px-[12px] z-0">
                    <div className="z-20 pr-[4px] flex items-center">
                        <svg fill="none" viewBox="0 0 24 24" width="20" height="20" className="text-[#667B99] pointer-events-none flex-shrink-0">
                            <path fill="#667B99" fillRule="evenodd" clipRule="evenodd" d="M11 5a6 6 0 1 0 0 12 6 6 0 0 0 0-12Zm-8 6a8 8 0 1 1 14.32 4.906l3.387 3.387a1 1 0 0 1-1.414 1.414l-3.387-3.387A8 8 0 0 1 3 11Z" />
                        </svg>
                    </div>
                    <input
                        ref={inputRef}
                        data-search-input="true"
                        type="text"
                        placeholder={t('nav.search', { defaultValue: 'Search' })}
                        value={searchQuery}
                        onChange={(e) => {
                            setSearchQuery(e.target.value);
                            setShowResults(true);
                        }}
                        onFocus={() => {
                            setShowResults(true);
                            setIsSearchFocused(true);
                        }}
                        onBlur={() => setIsSearchFocused(false)}
                        onKeyDown={handleKeyDown}
                        className="relative z-20 flex-1 text-[15px] tracking-[0px] text-black dark:text-white py-[11px] px-[4px] leading-[18px] min-w-0 my-[2px] bg-transparent border-none outline-none placeholder-[#667B99]"
                    />
                    {!searchQuery && !isSearchFocused && (
                        <kbd
                            aria-hidden="true"
                            className="z-20 pointer-events-none select-none px-1.5 py-0.5 text-[11px] font-semibold leading-none text-[#667B99] bg-white/80 dark:bg-dark-bg border border-[#dce2ea] dark:border-dark-border rounded-[5px]"
                        >
                            /
                        </kbd>
                    )}
                    {searchQuery && (
                        <button onClick={clearSearch} className="z-20 text-gray-500 dark:text-[#667b99] hover:text-gray-700 dark:hover:text-white">
                            <FiX size={16} />
                        </button>
                    )}
                    <div className="z-10 absolute inset-0 rounded-[10px] bg-[#EFF2F6] dark:bg-[#161e27] border border-transparent"></div>
                </div>

                {/* Dropdown Results */}
                {showResults && (searchQuery.trim() || loading) && (
                    <div className="absolute top-full left-0 right-0 mt-2 bg-white dark:bg-dark-bg border border-gray-200 dark:border-dark-border rounded-2xl shadow-xl z-50 overflow-hidden min-h-[100px] max-h-[80vh] flex flex-col">
                        <div className="p-3 border-b border-gray-100 dark:border-dark-border bg-gray-50/50 dark:bg-dark-surface/50">
                            <p className="text-[15px] font-medium text-gray-900 dark:text-dark-text">
                                {t('search.searching_for', { query: searchQuery })}
                            </p>
                        </div>

                        <div className="overflow-y-auto flex-1">
                            {searchResultsContent}
                        </div>
                    </div>
                )}
            </div>

            {/* Pinned Feeds - Only for Logged In Users */}
            {isAuthenticated && (
                <div className="flex flex-col gap-[2px]">
                    {pinnedFeeds.map((feed: any) => {
                        const name = feed.name?.toLowerCase() || '';
                        const isFollowing = feedActionKey(feed) === 'following';
                        const isNews = name.includes('news');
                        const isScience = name.includes('science');
                        const isDiscover = name.includes('discover') || name.includes('hot');
                        const isBirds = name.includes('birds') || feedActionKey(feed).includes('birds');

                        return (
                            <button
                                key={feedActionKey(feed)}
                                onClick={() => handleFeedClick(feed)}
                                className="w-full flex items-center gap-2 px-2 py-1.5 rounded-lg hover:bg-gray-100 dark:hover:bg-white/5 transition-colors text-left group"
                            >
                                <div className={cn(
                                    "w-5 h-5 rounded-[4px] flex-shrink-0 flex items-center justify-center overflow-hidden",
                                    isFollowing || isScience || isDiscover || isBirds ? "bg-primary-500" : (isNews ? "bg-gray-500 dark:bg-[#405168]" : "bg-gray-200 dark:bg-[#111822]")
                                )}>
                                    {isFollowing ? (
                                        <svg fill="none" viewBox="0 0 24 24" width="14" height="14">
                                            <path fill="#FFFFFF" d="M7.002 5a1 1 0 0 0-2 0v11.587l-1.295-1.294a1 1 0 0 0-1.414 1.414l3.002 3a1 1 0 0 0 1.414 0l2.998-3a1 1 0 0 0-1.414-1.414l-1.291 1.292V5ZM16 16a1 1 0 1 0 0 2h4a1 1 0 1 0 0-2h-4Zm-3-4a1 1 0 0 1 1-1h6a1 1 0 1 1 0 2h-6a1 1 0 0 1-1-1Zm-1-6a1 1 0 1 0 0 2h8a1 1 0 1 0 0-2h-8Z" />
                                        </svg>
                                    ) : isNews ? (
                                        <svg fill="none" viewBox="0 0 24 24" width="12" height="12">
                                            <path fill="#FFFFFF" d="M19 5H5a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2V7a2 2 0 0 0-2-2Zm-5 10H7a1 1 0 1 1 0-2h7a1 1 0 1 1 0 2Zm3-4H7a1 1 0 1 1 0-2h10a1 1 0 1 1 0 2Z" />
                                        </svg>
                                    ) : isScience ? (
                                        <svg fill="none" viewBox="0 0 24 24" width="12" height="12">
                                            <path fill="#FFFFFF" d="M18.5 20h-13a.5.5 0 0 1-.41-.787L11 10.158V4.5a.5.5 0 0 1 .5-.5h1a.5.5 0 0 1 .5.5v5.658l5.91 9.055a.5.5 0 0 1-.41.787ZM12 4v6.5a.5.5 0 0 1-.09.287L7.02 18h9.96l-4.89-7.213a.5.5 0 0 1-.09-.287V4h-1Z" />
                                        </svg>
                                    ) : isDiscover ? (
                                        <svg fill="none" viewBox="0 0 24 24" width="12" height="12">
                                            <path fill="#FFFFFF" d="M17.657 16.657L13.414 20.9a1.998 1.998 0 0 1-2.828 0l-4.244-4.243a8 8 0 1 1 11.314 0zM12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z" />
                                        </svg>
                                    ) : isBirds ? (
                                        <BsSoundwave className="text-white" size={14} />
                                    ) : (
                                        feed.avatar || feed.avatarUrl ? (
                                            <img src={feed.avatar || feed.avatarUrl} alt="" className="w-full h-full object-cover" />
                                        ) : (
                                            <span className="text-[10px] font-bold text-gray-500 dark:text-[#a5b2c5]">
                                                {feed.name?.[0].toUpperCase()}
                                            </span>
                                        )
                                    )}
                                </div>
                                <span className="text-[15px] font-normal text-gray-900 dark:text-white truncate group-hover:underline transition-all">
                                    {feed.name}
                                </span>
                            </button>
                        );
                    })}

                    <button
                        onClick={() => navigate('/feeds')}
                        className="w-full flex items-center gap-2 px-2 py-1.5 rounded-lg hover:bg-gray-100 dark:hover:bg-white/5 transition-colors text-left group"
                    >
                        <div className="w-5 h-5 rounded-[4px] bg-gray-100 dark:bg-[#19222e] flex-shrink-0 flex items-center justify-center">
                            <FiPlus size={16} className="text-gray-500 dark:text-[#a5b2c5]" />
                        </div>
                        <span className="text-[15px] font-normal text-gray-500 dark:text-[#a5b2c5] group-hover:text-gray-900 dark:group-hover:text-white transition-colors">
                            {t('sidebar.more_feeds')}
                        </span>
                    </button>
                </div>
            )}

            {/* Suggested Users / Onboarding - Only for Logged In Users */}
            {isAuthenticated && <OnboardingCard />}

            {/* Trending Topics - Only show if not on Explore or Search page */}
            {!isExplorePage && <TrendingSection />}

            {/* Footer Links */}
            <div className="text-[13.1px] tracking-[0px] text-[#8798B0] leading-[17px] select-none">
                <a href="https://bskyclone.site/support" target="_blank" rel="noopener noreferrer" className="text-[#405168] dark:text-[#dce2ea] hover:underline">Feedback</a>
                <span className="text-[#8798B0]"> ∙ </span>
                <a href="/settings/privacy" onClick={(e) => { e.preventDefault(); navigate('/settings/privacy'); }} className="text-[#405168] dark:text-[#dce2ea] hover:underline">Privacy</a>
                <span className="text-[#8798B0]"> ∙ </span>
                <a href="/settings/about" onClick={(e) => { e.preventDefault(); navigate('/settings/about'); }} className="text-[#405168] dark:text-[#dce2ea] hover:underline">Terms</a>
                <span className="text-[#8798B0]"> ∙ </span>
                <a href="https://blueskyweb.zendesk.com/hc/en-us" target="_blank" rel="noopener noreferrer" className="text-[#405168] dark:text-[#dce2ea] hover:underline">Help</a>
            </div>
        </div>
    );
};

export default RightSidebar;
