import React, { useEffect, useRef, useState } from 'react';
import { useParams, useNavigate, useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { FiMessageSquare } from 'react-icons/fi';
import { useAppSelector } from '../hooks/useAppSelector';
import { useAppDispatch } from '../hooks/useAppDispatch';
import { useDocumentTitle } from '../hooks/useDocumentTitle';
import { fetchPostById, fetchPostQuotes } from '../redux/slices/postsSlice';
import { RootState } from '../redux/store';
import { Post } from '../types';
import PostCard from '../components/feed/PostCard';

type QuoteSort = 'latest' | 'top';

interface QuoteTabState {
    posts: Post[];
    cursor: string | null;
    hasMore: boolean;
    fetched: boolean;
    loading: boolean;
}

const INITIAL_LIMIT = 20;
const NEXT_LIMIT = 20;

const createEmptyTabState = (): QuoteTabState => ({
    posts: [],
    cursor: null,
    hasMore: true,
    fetched: false,
    loading: false,
});

const getQuoteKey = (post: Post): string => post.uri || post.id;

const PostQuotesPage: React.FC = () => {
    const { handle, postId } = useParams<{ handle: string; postId: string }>();
    const [searchParams, setSearchParams] = useSearchParams();
    const navigate = useNavigate();
    const dispatch = useAppDispatch();
    const { t } = useTranslation();

    const initialSort: QuoteSort = searchParams.get('sort') === 'top' ? 'top' : 'latest';
    const [activeSort, setActiveSort] = useState<QuoteSort>(initialSort);

    const post = useAppSelector((s: RootState) =>
        s.posts.posts.find(p => p.tid === postId || p.id === postId) ||
        s.posts.threadPosts.find(p => p.tid === postId || p.id === postId)
    );

    const [tabState, setTabState] = useState<Record<QuoteSort, QuoteTabState>>({
        latest: createEmptyTabState(),
        top: createEmptyTabState(),
    });

    const scrollPositionsRef = useRef<Record<QuoteSort, number>>({ latest: 0, top: 0 });
    const observerTarget = useRef<HTMLDivElement>(null);
    const postUri = post?.uri;
    const rawHandle = post?.author?.handle || handle;
    const pageTitle = rawHandle ? `${t('post.post_by', 'Post by')} @${rawHandle.replace(/^@/, '')}` : t('post.title');
    useDocumentTitle(pageTitle);

    const activeState = tabState[activeSort];

    // Sync active tab when URL query changes externally
    useEffect(() => {
        const paramSort: QuoteSort = searchParams.get('sort') === 'top' ? 'top' : 'latest';
        if (paramSort !== activeSort) {
            setActiveSort(paramSort);
        }
    }, [searchParams]);

    // Load the post if we don't have it yet
    useEffect(() => {
        if (!post && postId) {
            dispatch(fetchPostById({ handle, uri: postId }));
        }
    }, [dispatch, post, postId, handle]);

    // Reset per-tab caches when switching to a different post
    useEffect(() => {
        setTabState({
            latest: createEmptyTabState(),
            top: createEmptyTabState(),
        });
        scrollPositionsRef.current = { latest: 0, top: 0 };
    }, [postUri]);

    // Initial fetch for the active tab once we have the URI
    useEffect(() => {
        if (!postUri || activeState.fetched || activeState.loading) return;
        const targetSort = activeSort;

        setTabState(prev => ({
            ...prev,
            [targetSort]: { ...prev[targetSort], loading: true },
        }));

        dispatch(fetchPostQuotes({ postUri, limit: INITIAL_LIMIT, sort: targetSort, cid: post?.cid }))
            .unwrap()
            .then(({ posts: fetched, cursor: nextCursor, hasMore: more }) => {
                setTabState(prev => ({
                    ...prev,
                    [targetSort]: {
                        posts: fetched,
                        cursor: nextCursor,
                        hasMore: more,
                        fetched: true,
                        loading: false,
                    },
                }));
            })
            .catch(() => {
                setTabState(prev => ({
                    ...prev,
                    [targetSort]: {
                        ...prev[targetSort],
                        hasMore: false,
                        fetched: true,
                        loading: false,
                    },
                }));
            });
    }, [dispatch, postUri, post?.cid, activeSort, activeState.fetched, activeState.loading]);

    // Infinite scroll for the active tab
    useEffect(() => {
        if (!activeState.hasMore || activeState.loading || !activeState.cursor || !postUri) return;
        const targetSort = activeSort;
        const currentCursor = activeState.cursor;

        const observer = new IntersectionObserver(
            entries => {
                if (entries[0].isIntersecting) {
                    setTabState(prev => ({
                        ...prev,
                        [targetSort]: { ...prev[targetSort], loading: true },
                    }));

                    dispatch(fetchPostQuotes({ postUri, cursor: currentCursor, limit: NEXT_LIMIT, sort: targetSort, cid: post?.cid }))
                        .unwrap()
                        .then(({ posts: fetched, cursor: nextCursor, hasMore: more }) => {
                            setTabState(prev => {
                                const existing = prev[targetSort].posts;
                                const seen = new Set(existing.map(getQuoteKey));
                                const unique = fetched.filter(p => !seen.has(getQuoteKey(p)));
                                return {
                                    ...prev,
                                    [targetSort]: {
                                        posts: [...existing, ...unique],
                                        cursor: nextCursor,
                                        hasMore: more,
                                        fetched: true,
                                        loading: false,
                                    },
                                };
                            });
                        })
                        .catch(() => {
                            setTabState(prev => ({
                                ...prev,
                                [targetSort]: { ...prev[targetSort], hasMore: false, loading: false },
                            }));
                        });
                }
            },
            { rootMargin: '600px', threshold: 0 }
        );

        if (observerTarget.current) observer.observe(observerTarget.current);
        return () => observer.disconnect();
    }, [dispatch, postUri, post?.cid, activeSort, activeState.hasMore, activeState.loading, activeState.cursor]);

    const handleSortChange = (nextSort: QuoteSort) => {
        if (nextSort === activeSort) return;
        scrollPositionsRef.current[activeSort] = window.scrollY;
        setActiveSort(nextSort);
        setSearchParams({ sort: nextSort }, { replace: true });
        requestAnimationFrame(() => {
            window.scrollTo({ top: scrollPositionsRef.current[nextSort] || 0, behavior: 'instant' as ScrollBehavior });
        });
    };

    const quoteCountLabel = post
        ? `${post.quotesCount} ${post.quotesCount === 1 ? t('post.quote_singular', 'quote') : t('post.quotes_lowercase', 'quotes')}`
        : null;

    return (
        <div className="min-h-screen bg-white dark:bg-dark-bg border-r border-[#DCE2EA] dark:border-dark-border pb-20">
            {/* Sticky Header matching Bluesky Quotes chrome */}
            <div className="sticky top-0 z-10 bg-white dark:bg-dark-bg border-b border-[#DCE2EA] dark:border-dark-border">
                <div className="flex items-center gap-3 px-4 py-2 min-h-[52px]">
                    <button
                        type="button"
                        aria-label={t('common.go_back', 'Go back')}
                        onClick={() => navigate(-1)}
                        className="flex items-center justify-center w-[33px] h-[33px] -ml-[3px] rounded-full hover:bg-gray-100 dark:hover:bg-dark-surface transition-colors cursor-pointer"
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
                    <div className="min-w-0">
                        <h1 className="text-[18.8px] leading-[22px] tracking-[0.25px] font-semibold text-black dark:text-dark-text">
                            {t('post.quotes', 'Quotes')}
                        </h1>
                        {quoteCountLabel && (
                            <p className="text-[13.1px] leading-[17px] text-[#405168] dark:text-[#8798B0]">
                                {quoteCountLabel}
                            </p>
                        )}
                    </div>
                </div>

                {/* Equal-width Latest | Top Tabs matching Bluesky */}
                <div className="flex flex-row">
                    {(['latest', 'top'] as QuoteSort[]).map((sortKey) => {
                        const isActive = activeSort === sortKey;
                        const label = sortKey === 'latest'
                            ? t('post.sort_latest', 'Latest')
                            : t('post.sort_top', 'Top');
                        return (
                            <button
                                key={sortKey}
                                type="button"
                                role="tab"
                                aria-selected={isActive}
                                data-testid={`quotesSortTab-${sortKey}`}
                                onClick={() => handleSortChange(sortKey)}
                                className={`flex-1 py-3 text-[15px] leading-[20px] font-semibold relative flex items-center justify-center transition-colors hover:bg-gray-50 dark:hover:bg-dark-surface/50 cursor-pointer ${
                                    isActive
                                        ? 'text-black dark:text-white'
                                        : 'text-[#405168] dark:text-[#8798B0]'
                                }`}
                            >
                                <span>{label}</span>
                                {isActive && (
                                    <span className="absolute bottom-0 h-[3px] w-14 rounded-full bg-[#006AFF]" />
                                )}
                            </button>
                        );
                    })}
                </div>
            </div>

            {/* Quotes List */}
            <div className="divide-y divide-gray-100 dark:divide-dark-border/50">
                {activeState.posts.map(quotePost => (
                    <PostCard key={getQuoteKey(quotePost)} post={quotePost} />
                ))}

                {activeState.loading && (
                    <div className="p-6 flex justify-center">
                        <div className="animate-spin rounded-full h-7 w-7 border-b-2 border-[#006AFF]" />
                    </div>
                )}

                {!activeState.loading && activeState.fetched && activeState.posts.length === 0 && (
                    <div className="flex flex-col items-center justify-center py-20 text-[#405168] dark:text-[#8798B0]">
                        <FiMessageSquare size={40} className="mb-3 opacity-40" />
                        <p className="font-medium text-[15px]">
                            {activeSort === 'top'
                                ? t('post.no_top_quotes', 'No top quotes yet')
                                : t('post.no_quotes', 'No quotes yet')}
                        </p>
                    </div>
                )}

                {/* Infinite scroll target */}
                <div ref={observerTarget} className="h-4" />
            </div>
        </div>
    );
};

export default PostQuotesPage;
