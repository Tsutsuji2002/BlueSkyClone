import React, { useEffect, useState } from 'react';
import { useSearchParams, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import Feed from '../components/feed/Feed';
import { FiArrowLeft, FiSearch, FiX, FiSliders } from 'react-icons/fi';
import { useAppDispatch } from '../hooks/useAppDispatch';
import { useAppSelector } from '../hooks/useAppSelector';
import { fetchPostsSearch, clearSearchResults as clearPostSearchResults } from '../redux/slices/postsSlice';
import { searchUsers, clearSearchResults as clearUserSearchResults } from '../redux/slices/userSlice';
import { RootState } from '../redux/store';
import LoadingIndicator from '../components/common/LoadingIndicator';
import Avatar from '../components/common/Avatar';
import UserHoverCard from '../components/common/UserHoverCard';
import { BsPatchCheckFill } from 'react-icons/bs';
import { useDocumentTitle } from '../hooks/useDocumentTitle';
import { openMobileMenu } from '../redux/slices/modalsSlice';
import { FiMenu } from 'react-icons/fi';
import SearchFilterModal, { SearchFilterState } from '../components/search/SearchFilterModal';
import { StarterPackView, useLazySearchStarterPacksQuery } from '../redux/api/starterPackApi';
import StarterPackCard from '../components/starterpack/StarterPackCard';

const compileSearchArgs = (baseQuery: string, filters: SearchFilterState) => {
    let qParts: string[] = [];

    const qStr = (filters.query || baseQuery).trim();
    if (qStr) qParts.push(qStr);

    if (filters.noneWords) {
        const words = filters.noneWords.trim().split(/\s+/);
        words.forEach(w => {
            if (w) qParts.push(`-${w.replace(/^-+/, '')}`);
        });
    }

    if (filters.exactPhrase) {
        qParts.push(`"${filters.exactPhrase.replace(/"/g, '')}"`);
    }

    if (filters.customRules) {
        filters.customRules.forEach(rule => {
            if (!rule.value.trim()) return;
            const prefix = rule.mode === 'exclude' ? '-' : '';
            const values = rule.value.trim().split(/\s+/);
            values.forEach(val => {
                if (!val) return;
                const cleanVal = val.replace(/^@/, '');
                if (rule.type === 'author') {
                    qParts.push(`${prefix}from:${cleanVal}`);
                } else if (rule.type === 'domain') {
                    qParts.push(`${prefix}domain:${cleanVal}`);
                } else if (rule.type === 'mentions') {
                    qParts.push(`${prefix}to:${cleanVal}`);
                }
            });
        });
    }

    const finalQuery = qParts.join(' ');

    let hasImages = filters.media === 'images' ? true : undefined;
    let hasVideo = filters.media === 'video' ? true : undefined;
    let hasLinks = filters.media === 'links' ? true : undefined;

    return {
        query: finalQuery || baseQuery,
        since: filters.since || undefined,
        until: filters.until || undefined,
        lang: filters.lang || undefined,
        author: filters.author || undefined,
        hasImages,
        hasVideo,
        hasLinks,
    };
};

const SearchPage: React.FC = () => {
    const [searchParams, setSearchParams] = useSearchParams();
    const query = searchParams.get('q') || '';
    const initialTab = query.startsWith('@') ? 'people' : (searchParams.get('tab') || 'top');
    const [activeTab, setActiveTab] = useState(initialTab);
    const navigate = useNavigate();
    const { t } = useTranslation();
    const dispatch = useAppDispatch();

    const { searchPostsByTab, searchHasMoreByTab, isLoading: isPostsLoading, searchFetchedByTab: postsFetchedByTab } = useAppSelector((state: RootState) => state.posts);
    const { searchResultsByTab, searchHasMoreByTab: searchUsersHasMoreByTab, searchLoading: isUsersLoading, searchFetchedByTab: usersFetchedByTab } = useAppSelector((state: RootState) => state.user);

    const [triggerSearchStarterPacks] = useLazySearchStarterPacksQuery();
    const [starterPackResults, setStarterPackResults] = useState<StarterPackView[]>([]);
    const [starterPackCursor, setStarterPackCursor] = useState<string | undefined>(undefined);
    const [starterPackHasMore, setStarterPackHasMore] = useState(false);
    const [starterPackFetched, setStarterPackFetched] = useState(false);
    const [starterPackLoading, setStarterPackLoading] = useState(false);
    const [starterPackLoadingMore, setStarterPackLoadingMore] = useState(false);

    const [inputValue, setInputValue] = useState(query);
    const [isFilterOpen, setIsFilterOpen] = useState(false);
    const [filters, setFilters] = useState<SearchFilterState>({});
    const limit = 20;

    const isLoading = activeTab === 'people'
        ? isUsersLoading
        : activeTab === 'starter-packs'
            ? starterPackLoading
            : isPostsLoading;

    const scrollPositionsRef = React.useRef<Record<string, number>>({});
    const prevActiveTab = React.useRef<string | null>(activeTab);
    const [visitedTabs, setVisitedTabs] = useState<Set<string>>(new Set([activeTab]));

    const activeFilterCount = Object.entries(filters).filter(([key, val]) => {
        if (!val) return false;
        if (Array.isArray(val)) return val.length > 0;
        if (typeof val === 'string') return val.trim() !== '';
        return true;
    }).length;

    useEffect(() => {
        if (activeTab && !visitedTabs.has(activeTab)) {
            setVisitedTabs(prev => {
                if (prev.has(activeTab)) return prev;
                const next = new Set(prev);
                next.add(activeTab);
                return next;
            });
        }
    }, [activeTab]);

    useEffect(() => {
        dispatch(clearPostSearchResults());
        dispatch(clearUserSearchResults());
        setStarterPackResults([]);
        setStarterPackCursor(undefined);
        setStarterPackHasMore(false);
        setStarterPackFetched(false);
        scrollPositionsRef.current = {};
        setVisitedTabs(new Set([activeTab]));
        window.scrollTo(0, 0);
    }, [query, dispatch]);

    React.useLayoutEffect(() => {
        if (activeTab && activeTab !== prevActiveTab.current) {
            const targetScroll = scrollPositionsRef.current[activeTab] || 0;
            window.scrollTo({ top: targetScroll, behavior: 'instant' });
            prevActiveTab.current = activeTab;
        }
    }, [activeTab]);

    useEffect(() => {
        setInputValue(query);
        if (query) {
            if (activeTab === 'starter-packs') {
                if (!starterPackFetched && !starterPackLoading) {
                    setStarterPackLoading(true);
                    triggerSearchStarterPacks({ q: query, limit: 25 })
                        .unwrap()
                        .then((res) => {
                            setStarterPackResults(res.starterPacks || []);
                            setStarterPackCursor(res.cursor);
                            setStarterPackHasMore(!!res.cursor && (res.starterPacks?.length || 0) > 0);
                            setStarterPackFetched(true);
                        })
                        .catch(() => {
                            setStarterPackResults([]);
                            setStarterPackHasMore(false);
                            setStarterPackFetched(true);
                        })
                        .finally(() => {
                            setStarterPackLoading(false);
                        });
                }
                return;
            }

            const isFetched = activeTab === 'people' 
                ? !!usersFetchedByTab?.[activeTab]
                : !!postsFetchedByTab?.[activeTab];
            
            if (!isFetched && !isLoading) {
                if (activeTab === 'people') {
                    const userQuery = query.startsWith('@') ? query.slice(1) : query;
                    dispatch(searchUsers({ query: userQuery, skip: 0, take: limit, tab: activeTab }));
                } else {
                    const compiled = compileSearchArgs(query, filters);
                    dispatch(fetchPostsSearch({ ...compiled, skip: 0, take: limit, tab: activeTab }));
                }
            }
        }
    }, [dispatch, query, activeTab, isLoading, postsFetchedByTab, usersFetchedByTab, starterPackFetched, starterPackLoading, triggerSearchStarterPacks]);

    const handleSearch = (e: React.FormEvent) => {
        e.preventDefault();
        if (inputValue.trim()) {
            const nextTab = inputValue.trim().startsWith('@') ? 'people' : activeTab;
            setSearchParams({ q: inputValue.trim(), tab: nextTab });
            setActiveTab(nextTab);
            scrollPositionsRef.current = {};
            window.scrollTo(0, 0);
        }
    };

    const handleTabChange = (tab: string) => {
        if (tab === activeTab) return;
        scrollPositionsRef.current[activeTab] = window.scrollY;
        setActiveTab(tab);
        setSearchParams({ q: query, tab });
    };

    const handleLoadMore = () => {
        if (query) {
            if (activeTab === 'starter-packs') {
                if (!starterPackCursor || starterPackLoadingMore) return;
                setStarterPackLoadingMore(true);
                triggerSearchStarterPacks({ q: query, limit: 25, cursor: starterPackCursor })
                    .unwrap()
                    .then((res) => {
                        const incoming = res.starterPacks || [];
                        setStarterPackResults((prev) => {
                            const seen = new Set(prev.map((p) => p.uri));
                            return [...prev, ...incoming.filter((p) => !seen.has(p.uri))];
                        });
                        setStarterPackCursor(res.cursor);
                        setStarterPackHasMore(!!res.cursor && incoming.length > 0);
                    })
                    .catch(() => {
                        setStarterPackHasMore(false);
                    })
                    .finally(() => {
                        setStarterPackLoadingMore(false);
                    });
                return;
            }

            const currentResults = activeTab === 'people' 
                ? (searchResultsByTab?.[activeTab] || [])
                : (searchPostsByTab?.[activeTab] || []);
            const currentCount = currentResults.length;

            if (activeTab === 'people') {
                const userQuery = query.startsWith('@') ? query.slice(1) : query;
                dispatch(searchUsers({ query: userQuery, skip: currentCount, take: limit, tab: activeTab }));
            } else {
                const compiled = compileSearchArgs(query, filters);
                dispatch(fetchPostsSearch({ ...compiled, skip: currentCount, take: limit, tab: activeTab }));
            }
        }
    };

    const handleApplyFilters = (newFilters: SearchFilterState) => {
        setFilters(newFilters);
        dispatch(clearPostSearchResults());
        scrollPositionsRef.current = {};
        window.scrollTo(0, 0);
        if (query || newFilters.query) {
            const compiled = compileSearchArgs(query, newFilters);
            dispatch(fetchPostsSearch({ ...compiled, skip: 0, take: limit, tab: activeTab }));
        }
    };

    const handleResetFilters = () => {
        setFilters({});
        dispatch(clearPostSearchResults());
        scrollPositionsRef.current = {};
        window.scrollTo(0, 0);
        if (query) {
            dispatch(fetchPostsSearch({ query, skip: 0, take: limit, tab: activeTab }));
        }
    };

    useDocumentTitle(t('nav.explore', 'Explore'));

    const { isAuthenticated } = useAppSelector((state: RootState) => state.auth);
    const [isFocused, setIsFocused] = useState(false);

    const tabs = [
        { id: 'top', label: t('search.top', { defaultValue: 'Top' }) },
        { id: 'latest', label: t('search.latest', { defaultValue: 'Latest' }) },
        { id: 'people', label: t('search.people', { defaultValue: 'People' }) },
        { id: 'media', label: t('search.media', { defaultValue: 'Media' }) },
        { id: 'starter-packs', label: t('search.starter_packs', { defaultValue: 'Starter packs' }) }
    ];

    if (!isAuthenticated) {
        return (
            <div className="min-h-screen bg-white dark:bg-dark-bg border-r border-gray-200 dark:border-dark-border pb-[80px]">
                <div className="sticky top-0 z-30 bg-white dark:bg-dark-bg">
                    <div className="flex items-center gap-4 px-4 py-3">
                        <button
                            onClick={() => dispatch(openMobileMenu())}
                            className="p-1 -ml-1 hover:bg-gray-100 dark:hover:bg-dark-surface rounded-full transition-colors flex-shrink-0"
                        >
                            <FiMenu size={22} className="text-gray-900 dark:text-dark-text" />
                        </button>
                        <h2 className="text-[20px] font-bold text-gray-900 dark:text-dark-text">
                            {t('nav.explore', { defaultValue: 'Explore' })}
                        </h2>
                    </div>

                    <div className="px-4 pb-3 flex gap-2">
                        <form onSubmit={handleSearch} className="flex-1 relative group">
                            <FiSearch className="absolute left-3 top-1/2 -translate-y-1/2 text-gray-400 focus-within:text-primary-500 transition-colors" size={18} />
                            <input
                                type="text"
                                data-search-input="true"
                                value={inputValue}
                                onChange={(e) => {
                                    setInputValue(e.target.value);
                                    if (e.target.value.trim() !== '') {
                                        const q = e.target.value.trim().startsWith('@') ? e.target.value.trim().slice(1) : e.target.value.trim();
                                        dispatch(searchUsers({ query: q, skip: 0, take: 10 }));
                                    }
                                }}
                                onFocus={() => setIsFocused(true)}
                                onBlur={() => setTimeout(() => setIsFocused(false), 200)}
                                placeholder={t('explore.search_placeholder_long', { defaultValue: 'Search posts, users, or feeds' })}
                                className="w-full bg-[#EFF3F4] dark:bg-dark-surface py-[10px] pl-11 pr-10 rounded-full text-[15px] focus:bg-gray-200 dark:focus:bg-dark-border focus:outline-none transition-colors dark:text-dark-text placeholder-[#536471]"
                            />
                            {inputValue && (
                                <button
                                    type="button"
                                    onClick={() => setInputValue('')}
                                    className="absolute right-3 top-1/2 -translate-y-1/2 text-gray-400 hover:text-gray-600 dark:hover:text-dark-text p-1"
                                >
                                    <FiX size={16} />
                                </button>
                            )}
                        </form>
                        {(isFocused || inputValue) && (
                            <button 
                                onClick={() => {
                                    setInputValue('');
                                    setSearchParams({});
                                }}
                                className="text-primary-500 font-medium text-[15px] px-1 hover:underline whitespace-nowrap"
                            >
                                {t('common.cancel', { defaultValue: 'Cancel' })}
                            </button>
                        )}
                    </div>
                </div>

                <div className="bg-white dark:bg-dark-bg min-h-[calc(100vh-120px)] border-t border-gray-100 dark:border-dark-border">
                    {inputValue.trim() === '' ? (
                        <div className="flex flex-col items-center justify-center py-20 px-6 text-center">
                            <div className="mb-4">
                                <FiSearch className="text-gray-400 dark:text-dark-text-secondary" size={48} strokeWidth={2.5} />
                            </div>
                            <p className="text-gray-500 dark:text-dark-text-secondary text-[15px] font-medium max-w-xs">
                                {t('explore.guest_hero_text', { defaultValue: 'Search posts, users, and feeds on Bluesky' })}
                            </p>
                        </div>
                    ) : (
                        <div className="flex flex-col">
                            <div className="px-4 py-3 border-b border-gray-100 dark:border-dark-border">
                                <span className="text-[15px] text-gray-900 dark:text-dark-text">
                                    {t('search.search_for', { defaultValue: 'Search for' })} "{inputValue}"
                                </span>
                            </div>
                            
                            <div className="divide-y divide-gray-100 dark:divide-dark-border">
                                {isUsersLoading && (searchResultsByTab?.['people'] || []).length === 0 ? (
                                    <div className="flex justify-center py-8">
                                        <LoadingIndicator size="md" />
                                    </div>
                                ) : (searchResultsByTab?.['people'] || []).map((user) => (
                                    <div
                                        key={user.id}
                                        onClick={() => navigate(`/profile/${user.handle}`)}
                                        className="flex gap-3 px-4 py-3 hover:bg-gray-50 dark:hover:bg-dark-surface cursor-pointer transition-colors"
                                    >
                                        <div className="flex-shrink-0 mt-0.5">
                                            <Avatar src={user.avatarUrl || user.avatar} alt={user.displayName || user.handle || '?'} size="md" />
                                        </div>
                                        
                                        <div className="flex-1 min-w-0 flex flex-col justify-center">
                                            <div className="flex items-center gap-1 leading-tight">
                                                <span className="font-bold text-[15px] text-gray-900 dark:text-dark-text truncate">
                                                    {user.displayName || user.handle || 'Unknown'}
                                                </span>
                                                {user.isVerified && <BsPatchCheckFill className="text-blue-500 flex-shrink-0" size={14} />}
                                            </div>
                                            <div className="text-gray-500 dark:text-dark-text-secondary text-[14px] truncate leading-tight mt-0.5">
                                                @{user.handle}
                                            </div>
                                        </div>
                                    </div>
                                ))}
                            </div>
                        </div>
                    )}
                </div>
            </div>
        );
    }

    return (
        <div className="min-h-screen bg-white dark:bg-dark-bg border-r border-gray-200 dark:border-dark-border">
            {/* Sticky Top Bar Container */}
            <div className="sticky top-0 z-30 bg-white/95 dark:bg-dark-bg/95 backdrop-blur-md border-b border-gray-200 dark:border-dark-border">
                {/* Search Header Row */}
                <div className="flex items-center gap-2 px-3 py-2.5">
                    <button
                        onClick={() => navigate(-1)}
                        className="p-2 hover:bg-gray-100 dark:hover:bg-dark-surface rounded-full transition-colors flex-shrink-0"
                    >
                        <FiArrowLeft size={20} className="text-gray-900 dark:text-dark-text" />
                    </button>

                    <form onSubmit={handleSearch} className="flex-1 relative group">
                        <FiSearch className="absolute left-4 top-1/2 -translate-y-1/2 text-gray-400 group-focus-within:text-primary-500 transition-colors" size={18} />
                        <input
                            type="text"
                            data-search-input="true"
                            value={inputValue}
                            onChange={(e) => setInputValue(e.target.value)}
                            placeholder={t('explore.search_placeholder', { defaultValue: 'Search' })}
                            className="w-full bg-[#EFF3F4] dark:bg-dark-surface py-2 pl-11 pr-10 rounded-full text-[15px] focus:bg-white dark:focus:bg-dark-bg border border-transparent focus:border-primary-500 outline-none transition-colors dark:text-dark-text placeholder-[#667B99]"
                        />
                        {inputValue && (
                            <button
                                type="button"
                                onClick={() => setInputValue('')}
                                className="absolute right-3 top-1/2 -translate-y-1/2 text-gray-400 hover:text-gray-600 dark:hover:text-dark-text p-1"
                            >
                                <FiX size={16} />
                            </button>
                        )}
                    </form>

                    {/* Filters Pill Button */}
                    <button
                        type="button"
                        onClick={() => setIsFilterOpen(true)}
                        className={`relative flex items-center gap-1.5 px-3 py-2 rounded-full text-[13.5px] font-medium transition-colors flex-shrink-0 ${
                            activeFilterCount > 0
                                ? 'bg-primary-500 text-white shadow-xs'
                                : 'bg-[#EFF3F4] dark:bg-dark-surface text-[#405168] dark:text-dark-text hover:bg-gray-200 dark:hover:bg-dark-border'
                        }`}
                        title={t('search.filters_title', { defaultValue: 'Filters' })}
                    >
                        <FiSliders size={16} />
                        <span className="hidden sm:inline">{t('search.filters_title', { defaultValue: 'Filters' })}</span>
                        {activeFilterCount > 0 && (
                            <span className="px-1.5 py-0.2 text-[11px] font-bold bg-white text-primary-600 rounded-full">
                                {activeFilterCount}
                            </span>
                        )}
                    </button>
                </div>

                {/* Search Tabs */}
                <div className="flex border-b border-gray-100 dark:border-dark-border overflow-x-auto no-scrollbar">
                    {tabs.map((tab) => (
                        <button
                            key={tab.id}
                            onClick={() => handleTabChange(tab.id)}
                            className={`flex-1 py-3 text-[15px] transition-colors ${activeTab === tab.id ? 'font-bold text-gray-900 dark:text-dark-text border-b-2 border-primary-500' : 'font-medium text-gray-500 dark:text-dark-text-secondary hover:bg-gray-50 dark:hover:bg-dark-surface'}`}>
                            {tab.label}
                        </button>
                    ))}
                </div>


            </div>

            {/* Results Container */}
            <div className="pb-20">
                {tabs.map((tab) => {
                    if (!visitedTabs.has(tab.id)) return null;

                    const currentPosts = searchPostsByTab?.[tab.id] || [];
                    const currentUsers = searchResultsByTab?.[tab.id] || [];
                    const currentHasMore = tab.id === 'people' 
                        ? (searchUsersHasMoreByTab?.[tab.id] ?? false)
                        : tab.id === 'starter-packs'
                            ? starterPackHasMore
                            : (searchHasMoreByTab?.[tab.id] ?? false);

                    const isTabLoading = isLoading && activeTab === tab.id;
                    const currentCount = tab.id === 'people'
                        ? currentUsers.length
                        : tab.id === 'starter-packs'
                            ? starterPackResults.length
                            : currentPosts.length;
                    const hasNoResults = !isTabLoading && currentCount === 0;

                    return (
                        <div key={tab.id} hidden={activeTab !== tab.id} style={{ display: activeTab === tab.id ? 'block' : 'none' }}>
                            {(isTabLoading && currentCount === 0) ? (
                                <div className="flex justify-center py-20">
                                    <LoadingIndicator size="lg" />
                                </div>
                            ) : hasNoResults ? (
                                <div className="flex flex-col items-center justify-center py-20 px-6 text-center">
                                    <div className="w-20 h-20 bg-gray-50 dark:bg-dark-surface rounded-full flex items-center justify-center mb-6">
                                        <FiSearch className="text-gray-300" size={40} />
                                    </div>
                                    <h2 className="text-xl font-bold text-gray-900 dark:text-dark-text mb-2">
                                        {t('search.no_results_title', { defaultValue: 'No results' })}
                                    </h2>
                                    <p className="text-gray-500 dark:text-dark-text-secondary">
                                        {t('search.no_results_desc', { defaultValue: 'We couldn\'t find anything for "{{query}}"', query })}
                                    </p>
                                    {activeFilterCount > 0 && (
                                        <button
                                            onClick={handleResetFilters}
                                            className="mt-4 text-primary-500 text-sm font-semibold hover:underline"
                                        >
                                            {t('search.clear_filters', { defaultValue: 'Clear filters and try again' })}
                                        </button>
                                    )}
                                </div>
                            ) : tab.id === 'people' ? (
                                <div className="divide-y divide-gray-100 dark:divide-dark-border">
                                    {currentUsers.map((user) => (
                                        <div
                                            key={user.id}
                                            onClick={() => navigate(`/profile/${user.handle}`)}
                                            className="flex items-center gap-3 px-4 py-4 hover:bg-gray-50 dark:hover:bg-dark-surface cursor-pointer transition-colors"
                                        >
                                            <UserHoverCard user={user}>
                                                <div onClick={(e) => e.stopPropagation()}>
                                                    <Avatar src={user.avatarUrl || user.avatar} alt={user.displayName || user.handle || '?'} size="lg" />
                                                </div>
                                            </UserHoverCard>

                                            <div className="flex-1 min-w-0">
                                                <div className="flex items-center gap-1">
                                                    <UserHoverCard user={user}>
                                                        <span className="font-bold text-gray-900 dark:text-dark-text truncate">{user.displayName || user.handle || 'Unknown'}</span>
                                                    </UserHoverCard>
                                                    {user.isVerified && <BsPatchCheckFill className="text-blue-500 flex-shrink-0" size={14} />}
                                                </div>
                                                <div className="text-gray-500 dark:text-dark-text-secondary text-[15px] truncate">@{user.handle}</div>
                                                {user.bio && (
                                                    <div className="text-gray-900 dark:text-dark-text text-[15px] mt-1 line-clamp-2">{user.bio}</div>
                                                )}
                                            </div>
                                        </div>
                                    ))}
                                </div>
                            ) : tab.id === 'starter-packs' ? (
                                <div>
                                    {starterPackResults.map((pack) => (
                                        <StarterPackCard
                                            key={pack.uri}
                                            starterPack={pack}
                                            variant="row"
                                        />
                                    ))}
                                    {currentHasMore && (
                                        <div className="flex justify-center py-6">
                                            <button
                                                type="button"
                                                onClick={handleLoadMore}
                                                disabled={starterPackLoadingMore}
                                                className="px-5 py-2 rounded-full bg-[#EFF2F6] hover:bg-[#DCE2EA] dark:bg-dark-surface dark:hover:bg-dark-border text-[14px] font-semibold text-[#232E3E] dark:text-dark-text transition-colors disabled:opacity-50 cursor-pointer"
                                            >
                                                {starterPackLoadingMore
                                                    ? t('common.loading', { defaultValue: 'Loading...' })
                                                    : t('search.load_more', { defaultValue: 'Load more' })}
                                            </button>
                                        </div>
                                    )}
                                </div>
                            ) : (
                                <Feed 
                                    feedId={`search_${tab.id}_${query}`}
                                    posts={currentPosts} 
                                    isLoading={isTabLoading}
                                    hasMore={currentHasMore}
                                    onLoadMore={handleLoadMore}
                                    emptyMessage={t('search.no_results_title', { defaultValue: 'No results' })}
                                    isActive={activeTab === tab.id}
                                />
                            )}
                        </div>
                    );
                })}
            </div>

            {/* Redesigned Search Filter Modal */}
            <SearchFilterModal
                isOpen={isFilterOpen}
                onClose={() => setIsFilterOpen(false)}
                filters={filters}
                initialQuery={query}
                onApplyFilters={handleApplyFilters}
                onResetFilters={handleResetFilters}
            />
        </div>
    );
};

export default SearchPage;
