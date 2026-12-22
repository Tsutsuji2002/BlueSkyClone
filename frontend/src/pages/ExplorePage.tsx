import React, { useState, useEffect, useRef, useCallback } from 'react';
import { useNavigate } from 'react-router-dom';
import { useAppSelector } from '../hooks/useAppSelector';
import { useAppDispatch } from '../hooks/useAppDispatch';
import { RootState } from '../redux/store';
import { FiSearch, FiX, FiPlus, FiGrid, FiMenu, FiCheck, FiRefreshCw } from 'react-icons/fi';
import { BsPatchCheckFill } from 'react-icons/bs';

import { useTranslation } from 'react-i18next';
import LoadingIndicator from '../components/common/LoadingIndicator';
import { cn } from '../utils/classNames';
import { Feed } from '../types';
import FeedComponent from '../components/feed/Feed';
import FeedAvatar from '../components/common/FeedAvatar';
import Avatar from '../components/common/Avatar';
import UserHoverCard from '../components/common/UserHoverCard';
import { openMobileMenu } from '../redux/slices/modalsSlice';
import { fetchTrending, fetchInterestsList } from '../redux/slices/trendingSlice';
import { fetchSelectedInterests } from '../redux/slices/userSlice';
import { fetchTrendingFeeds, pinFeed, unpinFeed, fetchSubscribedFeeds, fetchFeedPostsStreaming } from '../redux/slices/feedsSlice';
import { hydrateInteractionsAsync } from '../redux/slices/postsSlice';
import { mapAtProtoPostToPost } from '../utils/postMapper';
import PostCard from '../components/feed/PostCard';
import PostSkeleton from '../components/feed/PostSkeleton';
import SuggestedUsersForExplore from '../components/explore/SuggestedUsersForExplore';
import api from '../utils/api';
import InterestsEditor from '../components/feed/InterestsEditor';
import { useDocumentTitle } from '../hooks/useDocumentTitle';
import { feedActionKey, getFeedRoute } from '../utils/feedKeys';
import { useGetSuggestedStarterPacksQuery } from '../redux/api/starterPackApi';

// Deterministic avatar colour from handle string
const AVATAR_COLORS = ['4f46e5','0284c7','059669','d97706','dc2626','7c3aed','0891b2','65a30d'];
const avatarBg = (seed: string) => AVATAR_COLORS[seed.charCodeAt(0) % AVATAR_COLORS.length];
const uiAvatar = (name: string) => `https://ui-avatars.com/api/?name=${encodeURIComponent(name)}&background=${avatarBg(name)}&color=fff&size=80&bold=true`;


// ─────────────────────────────────────────────────────────────────────────────
// StarterPacksExploreSection – Bluesky-style starter pack cards with
const FALLBACK_STARTER_PACKS = [
    {
        uri: 'at://did:plc:wi7bstljuyjgn26su62xdg2j/app.bsky.graph.starterpack/3lg3zaxppsp2a',
        cleanUrl: '/starter-pack/booksinwales.bsky.social/3lg3zaxppsp2a',
        record: { name: 'BookSky 💙 📚', description: 'Book lovers, authors, reviewers, librarians, and publishers on Bluesky.' },
        creator: { handle: 'booksinwales.bsky.social', displayName: 'BookSky' },
        listItemsSample: [
            { subject: { did: 'b1', handle: 'booksinwales.bsky.social', avatar: 'https://cdn.bsky.app/img/avatar/plain/did:plc:wi7bstljuyjgn26su62xdg2j/bafkreic7x' } },
            { subject: { did: 'b2', handle: 'author1.bsky.social', avatar: 'https://i.pravatar.cc/80?img=47' } },
            { subject: { did: 'b3', handle: 'publisher.bsky.social', avatar: 'https://i.pravatar.cc/80?img=53' } },
            { subject: { did: 'b4', handle: 'reviewer.bsky.social', avatar: 'https://i.pravatar.cc/80?img=12' } },
            { subject: { did: 'b5', handle: 'novelist.bsky.social', avatar: 'https://i.pravatar.cc/80?img=15' } },
            { subject: { did: 'b6', handle: 'reading.bsky.social', avatar: 'https://i.pravatar.cc/80?img=33' } },
            { subject: { did: 'b7', handle: 'books.bsky.social', avatar: 'https://i.pravatar.cc/80?img=68' } },
            { subject: { did: 'b8', handle: 'litagent.bsky.social', avatar: 'https://i.pravatar.cc/80?img=60' } },
            { subject: { did: 'b9', handle: 'library.bsky.social', avatar: 'https://i.pravatar.cc/80?img=59' } },
            { subject: { did: 'b10', handle: 'poetry.bsky.social', avatar: 'https://i.pravatar.cc/80?img=45' } },
            { subject: { did: 'b11', handle: 'bookworm.bsky.social', avatar: 'https://i.pravatar.cc/80?img=22' } },
        ],
        list: { listItemCount: 149 },
    },
    {
        uri: 'at://did:plc:u4gijebxiyipefl252iox443/app.bsky.graph.starterpack/3lb55wilzs72x',
        cleanUrl: '/starter-pack/ilahey.com/3lb55wilzs72x',
        record: { name: 'BlueSky Celebrities', description: 'Actors, musicians, TV hosts, and famous personalities on Bluesky.' },
        creator: { handle: 'ilahey.com', displayName: 'Ian Lahey' },
        listItemsSample: [
            { subject: { did: 'c1', handle: 'ilahey.com', avatar: 'https://i.pravatar.cc/80?img=32' } },
            { subject: { did: 'c2', handle: 'celeb2.bsky.social', avatar: 'https://i.pravatar.cc/80?img=44' } },
            { subject: { did: 'c3', handle: 'celeb3.bsky.social', avatar: 'https://i.pravatar.cc/80?img=51' } },
            { subject: { did: 'c4', handle: 'celeb4.bsky.social', avatar: 'https://i.pravatar.cc/80?img=65' } },
            { subject: { did: 'c5', handle: 'celeb5.bsky.social', avatar: 'https://i.pravatar.cc/80?img=18' } },
            { subject: { did: 'c6', handle: 'celeb6.bsky.social', avatar: 'https://i.pravatar.cc/80?img=29' } },
            { subject: { did: 'c7', handle: 'celeb7.bsky.social', avatar: 'https://i.pravatar.cc/80?img=36' } },
            { subject: { did: 'c8', handle: 'celeb8.bsky.social', avatar: 'https://i.pravatar.cc/80?img=41' } },
            { subject: { did: 'c9', handle: 'celeb9.bsky.social', avatar: 'https://i.pravatar.cc/80?img=58' } },
            { subject: { did: 'c10', handle: 'celeb10.bsky.social', avatar: 'https://i.pravatar.cc/80?img=62' } },
            { subject: { did: 'c11', handle: 'celeb11.bsky.social', avatar: 'https://i.pravatar.cc/80?img=70' } },
        ],
        list: { listItemCount: 67 },
    },
    {
        uri: 'at://did:plc:v7gngzva22rilmcp6fiypowf/app.bsky.graph.starterpack/3lbcrdrart42l',
        cleanUrl: '/starter-pack/nickchillphoto.com/3lbcrdrart42l',
        record: { name: 'Top-Notch Nature Photographers 📷 Starter Pack', description: 'Incredible nature, landscape, and wildlife photographers sharing their work on Bluesky.' },
        creator: { handle: 'nickchillphoto.com', displayName: 'Nick Chill' },
        listItemsSample: [
            { subject: { did: 'n1', handle: 'nickchillphoto.com', avatar: 'https://i.pravatar.cc/80?img=14' } },
            { subject: { did: 'n2', handle: 'photo2.bsky.social', avatar: 'https://i.pravatar.cc/80?img=25' } },
            { subject: { did: 'n3', handle: 'photo3.bsky.social', avatar: 'https://i.pravatar.cc/80?img=37' } },
            { subject: { did: 'n4', handle: 'photo4.bsky.social', avatar: 'https://i.pravatar.cc/80?img=49' } },
            { subject: { did: 'n5', handle: 'photo5.bsky.social', avatar: 'https://i.pravatar.cc/80?img=52' } },
            { subject: { did: 'n6', handle: 'photo6.bsky.social', avatar: 'https://i.pravatar.cc/80?img=61' } },
            { subject: { did: 'n7', handle: 'photo7.bsky.social', avatar: 'https://i.pravatar.cc/80?img=64' } },
            { subject: { did: 'n8', handle: 'photo8.bsky.social', avatar: 'https://i.pravatar.cc/80?img=67' } },
            { subject: { did: 'n9', handle: 'photo9.bsky.social', avatar: 'https://i.pravatar.cc/80?img=69' } },
            { subject: { did: 'n10', handle: 'photo10.bsky.social', avatar: 'https://i.pravatar.cc/80?img=13' } },
            { subject: { did: 'n11', handle: 'photo11.bsky.social', avatar: 'https://i.pravatar.cc/80?img=27' } },
        ],
        list: { listItemCount: 95 },
    },
] as any[];


const MAX_VISIBLE_AVATARS = 11;

const StarterPacksExploreSection: React.FC = () => {
    const navigate = useNavigate();
    // Use the same suggested packs API as real bsky.app Explore page
    const { data, isLoading } = useGetSuggestedStarterPacksQuery({ limit: 10 });

    const packs: any[] = (data?.starterPacks?.length ? data.starterPacks : FALLBACK_STARTER_PACKS).slice(0, 3);

    const getPackDetailUrl = (pack: any) => {
        if (pack.cleanUrl) return pack.cleanUrl;
        const rkey = pack.uri ? pack.uri.split('/').pop() : '1';
        const handle = pack.creator?.handle || 'unknown';
        return `/starter-pack/${handle}/${rkey}`;
    };

    return (
        <div className="flex flex-col bg-white dark:bg-dark-bg border-t border-[#dce2ea] dark:border-dark-border">
            {/* Header */}
            <div className="flex flex-row items-center p-[24px_16px_12px] gap-1">
                <div className="z-20 w-5 h-5 -ml-0.5 flex items-center justify-center">
                    <svg fill="none" width="20" viewBox="0 0 24 24" height="20" className="text-black dark:text-white">
                        <path fill="currentColor" fillRule="evenodd" clipRule="evenodd" d="M11.26 5.227 5.02 6.899c-.734.197-1.17.95-.973 1.685l1.672 6.24c.197.734.951 1.17 1.685.973l6.24-1.672c.734-.197 1.17-.951.973-1.685L12.945 6.2a1.375 1.375 0 0 0-1.685-.973Zm-6.566.459a2.632 2.632 0 0 0-1.86 3.223l1.672 6.24a2.632 2.632 0 0 0 3.223 1.861l6.24-1.672a2.631 2.631 0 0 0 1.861-3.223l-1.672-6.24a2.632 2.632 0 0 0-3.223-1.861l-6.24 1.672Z"></path>
                        <path fill="currentColor" fillRule="evenodd" clipRule="evenodd" d="M15.138 18.411a4.606 4.606 0 1 0 0-9.211 4.606 4.606 0 0 0 0 9.211Zm0 1.257a5.862 5.862 0 1 0 0-11.724 5.862 5.862 0 0 0 0 11.724Z"></path>
                    </svg>
                </div>
                <div className="text-[16.9px] leading-[22px] font-semibold text-black dark:text-white tracking-[0.25px] flex-1">
                    Starter Packs
                </div>
            </div>

            {/* Pack cards matching sample HTML */}
            {packs.map((pack: any) => {
                const members: any[] = pack.listItemsSample || [];
                const totalCount: number = pack.list?.listItemCount ?? members.length;
                const visibleMembers = members.slice(0, MAX_VISIBLE_AVATARS);
                const extraCount = Math.max(0, totalCount - MAX_VISIBLE_AVATARS);
                const packUrl = getPackDetailUrl(pack);

                return (
                    <div
                        key={pack.uri || packUrl}
                        className="px-4 pb-4"
                    >
                        <div
                            onClick={() => navigate(packUrl)}
                            className="w-full p-4 gap-3 border border-[#dce2ea] dark:border-dark-border rounded-[8px] overflow-hidden flex flex-col cursor-pointer hover:bg-[#eff2f6]/40 dark:hover:bg-dark-surface/40 transition-colors"
                        >
                            {/* Avatar row: matches sample HTML 98.3333% row width */}
                            <div className="flex flex-row items-center w-[98.3333%] relative">
                                {visibleMembers.map((item: any, i: number) => {
                                    const sub = item.subject || item;
                                    const avatarSrc = sub.avatar || uiAvatar(sub.displayName || sub.handle || String(i));
                                    return (
                                        <div key={sub.did || i} className="relative flex-shrink-0" style={{ width: '8.33333%', zIndex: 100 - i }}>
                                            <div className="relative w-[120%]">
                                                <div className="w-full pt-[100%] rounded-[999px] bg-[#f9fafb] dark:bg-dark-surface relative">
                                                    <div className="absolute inset-0">
                                                        <div className="overflow-hidden w-full h-full rounded-[999px] bg-[#f9fafb] dark:bg-dark-surface relative">
                                                            <img
                                                                src={avatarSrc}
                                                                alt=""
                                                                className="w-full h-full absolute left-0 top-0 object-cover"
                                                                style={{ objectPosition: '50% 50%' }}
                                                                onError={(e) => { (e.target as HTMLImageElement).src = uiAvatar(sub.handle || String(i)); }}
                                                            />
                                                        </div>
                                                        <div className="absolute inset-0 border border-[#dce2ea] dark:border-dark-border opacity-60 pointer-events-none rounded-[999px]" />
                                                    </div>
                                                </div>
                                            </div>
                                        </div>
                                    );
                                })}
                                {extraCount > 0 && (
                                    <div className="relative flex-shrink-0" style={{ width: '8.33333%', zIndex: 1 }}>
                                        <div className="relative w-[120%]">
                                            <div className="w-full pt-[100%] rounded-[999px] relative">
                                                <div className="absolute inset-0 rounded-[999px] flex items-center justify-center bg-[#8798b0]">
                                                    <span className="text-[15px] tracking-[0.25px] text-white leading-[20px] font-semibold">
                                                        +{extraCount}
                                                    </span>
                                                </div>
                                            </div>
                                        </div>
                                    </div>
                                )}
                            </div>

                            {/* Info row */}
                            <div className="w-full flex flex-row items-start gap-4 z-10">
                                <div className="flex-1 min-w-0">
                                    <div className="text-[15px] leading-[20px] tracking-[0.25px] font-semibold text-black dark:text-white truncate">
                                        {pack.record?.name || pack.name || 'Starter Pack'}
                                    </div>
                                    <div className="text-[13.1px] leading-[17px] tracking-[0.25px] text-[#405168] dark:text-dark-text-secondary truncate">
                                        By @{pack.creator?.handle || 'unknown'}
                                    </div>
                                </div>
                                <button
                                    onClick={(e) => { e.stopPropagation(); navigate(packUrl); }}
                                    className="flex-shrink-0 flex flex-row items-center justify-center bg-[#eff2f6] dark:bg-dark-surface rounded-[999px] px-3.5 py-2 gap-1 text-[13.1px] leading-[17px] font-medium text-[#405168] dark:text-dark-text hover:brightness-95 transition-all"
                                >
                                    Open pack
                                </button>
                            </div>
                        </div>
                    </div>
                );
            })}
        </div>
    );
};

const FEATURED_EXPLORE_FEEDS = [
    {
        id: 'fujifilm',
        uri: 'at://did:plc:z72i7hdynmk6r22z27h6tvur/app.bsky.feed.generator/whats-hot',
        name: 'Fujifilm Shooters',
        handle: 'bluesky.photography',
        avatar: 'https://cdn.bsky.app/img/avatar/plain/did:plc:z72i7hdynmk6r22z27h6tvur/bafkreic7x@jpeg'
    },
    {
        id: 'sciart',
        uri: 'at://did:plc:jfhpnnst6flqway4eaeqzj2a/app.bsky.feed.generator/for-science',
        name: 'SciArt 🐡',
        handle: 'flyingtrilobite.com',
        avatar: 'https://images.unsplash.com/photo-1579783902614-a3fb3927b675?auto=format&fit=crop&w=80&q=80'
    },
    {
        id: 'housing',
        uri: 'at://did:plc:y7crv2yh74s7qhmtx3mvbgv5/app.bsky.feed.generator/art-new',
        name: '#Housing+',
        handle: 'fema.monster',
        avatar: 'https://images.unsplash.com/photo-1560518883-ce09059eeffa?auto=format&fit=crop&w=80&q=80'
    },
    {
        id: 'nfl',
        uri: 'at://did:plc:kkf4naxqmweop7dv4l2iqqf5/app.bsky.feed.generator/verified-news',
        name: 'NFL+',
        handle: 'parkermolloy.com',
        avatar: 'https://images.unsplash.com/photo-1566577739112-5180d4bf9390?auto=format&fit=crop&w=80&q=80'
    },
    {
        id: 'artists-trending',
        uri: 'at://did:plc:z72i7hdynmk6r22z27h6tvur/app.bsky.feed.generator/whats-hot',
        name: 'Artists: Trending',
        handle: 'art.bsky.social',
        avatar: 'https://images.unsplash.com/photo-1579783900882-c0d3dad7b119?auto=format&fit=crop&w=80&q=80'
    },
    {
        id: 'science-feed',
        uri: 'at://did:plc:jfhpnnst6flqway4eaeqzj2a/app.bsky.feed.generator/for-science',
        name: 'Science',
        handle: 'science.bsky.social',
        avatar: 'https://images.unsplash.com/photo-1507668077129-56e32842fceb?auto=format&fit=crop&w=80&q=80'
    },
    {
        id: 'kamuixxxart',
        uri: 'at://did:plc:y7crv2yh74s7qhmtx3mvbgv5/app.bsky.feed.generator/art-new',
        name: 'kamuixxxart',
        handle: 'kamui.bsky.social',
        avatar: 'https://images.unsplash.com/photo-1534447677768-be436bb09401?auto=format&fit=crop&w=80&q=80'
    },
    {
        id: 'news-verified',
        uri: 'at://did:plc:kkf4naxqmweop7dv4l2iqqf5/app.bsky.feed.generator/verified-news',
        name: 'News: Verified',
        handle: 'news.bsky.social',
        avatar: 'https://images.unsplash.com/photo-1504711434969-e33886168f5c?auto=format&fit=crop&w=80&q=80'
    },
    {
        id: 'popular-friends',
        uri: 'at://did:plc:z72i7hdynmk6r22z27h6tvur/app.bsky.feed.generator/whats-hot',
        name: 'Popular With Friends',
        handle: 'friends.bsky.social',
        avatar: 'https://images.unsplash.com/photo-1511632765486-a01980e01a18?auto=format&fit=crop&w=80&q=80'
    },
    {
        id: 'booksky',
        uri: 'at://did:plc:jfhpnnst6flqway4eaeqzj2a/app.bsky.feed.generator/for-science',
        name: 'BookSky 📚',
        handle: 'books.bsky.social',
        avatar: 'https://images.unsplash.com/photo-1495446815901-a7297e633e8d?auto=format&fit=crop&w=80&q=80'
    }
];

const ExploreFeedBlock: React.FC<{ feed: typeof FEATURED_EXPLORE_FEEDS[0] }> = ({ feed }) => {
    const navigate = useNavigate();
    const dispatch = useAppDispatch();
    const [posts, setPosts] = useState<any[]>([]);
    const [loading, setLoading] = useState(true);

    useEffect(() => {
        let isMounted = true;
        setLoading(true);
        const safeFeedId = feed.uri.startsWith('at://') ? 'b64:' + btoa(feed.uri) : feed.uri;
        const endpoint = `/unified-feed?feedId=${encodeURIComponent(safeFeedId)}&take=8`;
        api.get(endpoint)
            .then((res: any) => {
                if (!isMounted) return;
                const fetched = res.data?.posts || res.posts || [];
                const mapped = fetched.slice(0, 8).map((p: any) => mapAtProtoPostToPost(p));
                setPosts(mapped);
                if (mapped.length > 0) {
                    dispatch((hydrateInteractionsAsync as any)(mapped));
                }
            })
            .catch(() => {})
            .finally(() => {
                if (isMounted) setLoading(false);
            });
        return () => { isMounted = false; };
    }, [feed.uri, dispatch]);

    // Do not preshow title during loading; show skeleton block
    if (loading) {
        return (
            <div className="p-4 border-t border-[#dce2ea] dark:border-dark-border flex flex-col gap-4">
                <PostSkeleton />
                <PostSkeleton />
            </div>
        );
    }

    // Hide feed completely if no posts available
    if (!posts || posts.length === 0) {
        return null;
    }

    // Render feed title card and posts TOGETHER once loaded
    return (
        <div className="flex flex-col border-t border-[#dce2ea] dark:border-dark-border mt-2">
            {/* Header Card */}
            <div 
                onClick={() => navigate(getFeedRoute(feed.uri))}
                className="flex flex-row items-center justify-between px-4 py-3 border-b border-[#dce2ea] dark:border-dark-border bg-white dark:bg-dark-bg cursor-pointer hover:bg-gray-50/50 dark:hover:bg-dark-surface/50 transition-colors"
            >
                <div className="flex flex-row items-center gap-3 min-w-0">
                    <div className="w-[36px] h-[36px] rounded-lg overflow-hidden bg-black flex-shrink-0">
                        <img src={feed.avatar} alt="" className="w-full h-full object-cover" onError={(e) => { (e.target as HTMLImageElement).src = uiAvatar(feed.name); }} />
                    </div>
                    <div className="flex flex-col min-w-0">
                        <span className="text-[15px] leading-[20px] font-semibold text-black dark:text-white truncate">
                            {feed.name}
                        </span>
                        <span className="text-[13.1px] leading-[17px] text-[#405168] dark:text-dark-text-secondary truncate">
                            By @{feed.handle}
                        </span>
                    </div>
                </div>
                <button 
                    className="text-[#8798b0] hover:text-black dark:hover:text-white p-1.5 rounded-full hover:bg-gray-100 dark:hover:bg-dark-surface transition-colors"
                    title="Pin feed"
                >
                    <svg fill="none" width="18" height="18" viewBox="0 0 24 24" className="text-[#8798b0]">
                        <path fill="currentColor" fillRule="evenodd" clipRule="evenodd" d="M6.5 3a1 1 0 0 1 1-1h9a1 1 0 0 1 1 1v3.997a6.25 6.25 0 0 0 1.83 4.42l.377.376A1 1 0 0 1 20 12.5V15a1 1 0 0 1-1 1h-6v5a1 1 0 1 1-2 0v-5H5a1 1 0 0 1-1-1v-2.5a1 1 0 0 1 .293-.707l.376-.377A6.25 6.25 0 0 0 6.5 6.996V3.001Zm2 1v2.997a8.25 8.25 0 0 1-2.416 5.834L6 12.914V14h12v-1.086l-.084-.083A8.25 8.25 0 0 1 15.5 6.997V4h-7Z"></path>
                    </svg>
                </button>
            </div>

            {/* Post Cards */}
            <div className="flex flex-col">
                {posts.map((post) => (
                    <PostCard key={post.id || post.uri} post={post} />
                ))}
            </div>
        </div>
    );
};

const ExploreFeedSection: React.FC<{ extraFeeds?: any[] }> = ({ extraFeeds = [] }) => {
    const [visibleCount, setVisibleCount] = useState(4);
    const observerTarget = useRef<HTMLDivElement>(null);

    const allFeeds = React.useMemo(() => {
        const combined = [...FEATURED_EXPLORE_FEEDS];
        if (extraFeeds && extraFeeds.length > 0) {
            extraFeeds.forEach((ef) => {
                const uri = ef.uri || ef.id;
                if (uri && !combined.some((f) => f.uri === uri || f.id === uri)) {
                    combined.push({
                        id: uri,
                        uri: uri,
                        name: ef.name || ef.displayName || 'Trending Feed',
                        handle: ef.handle || ef.creator?.handle || 'bluesky',
                        avatar: ef.avatarUrl || ef.avatar || uiAvatar(ef.name || 'Feed')
                    });
                }
            });
        }
        return combined;
    }, [extraFeeds]);

    const handleObserver = useCallback((entries: IntersectionObserverEntry[]) => {
        const [entry] = entries;
        if (entry.isIntersecting) {
            setVisibleCount((prev) => Math.min(prev + 3, allFeeds.length));
        }
    }, [allFeeds.length]);

    useEffect(() => {
        const target = observerTarget.current;
        if (!target) return;
        const observer = new IntersectionObserver(handleObserver, { threshold: 0.1, rootMargin: '200px' });
        observer.observe(target);
        return () => { observer.unobserve(target); };
    }, [handleObserver]);

    const visibleFeeds = allFeeds.slice(0, visibleCount);

    return (
        <div className="flex flex-col">
            {visibleFeeds.map((feed) => (
                <ExploreFeedBlock key={feed.id || feed.uri} feed={feed} />
            ))}
            {visibleCount < allFeeds.length && (
                <div ref={observerTarget} className="py-6 flex justify-center items-center">
                    <LoadingIndicator size="sm" />
                </div>
            )}
        </div>
    );
};

const ExplorePage: React.FC = () => {
    const { t } = useTranslation();
    const navigate = useNavigate();
    const dispatch = useAppDispatch();
    const { accounts, interests, topics } = useAppSelector((state: RootState) => state.trending);
    const { feeds, trendingFeeds, feedPosts, feedLoading, feedHasMore } = useAppSelector((state: RootState) => state.feeds);
    const currentUser = useAppSelector((state: RootState) => state.auth.user);
    const { isAuthenticated } = useAppSelector((state: RootState) => state.auth);
    const { selectedInterests } = useAppSelector((state: RootState) => state.user);
    const [searchQuery, setSearchQuery] = useState('');
    const [results, setResults] = useState<any[]>([]);
    const [loading, setLoading] = useState(false);
    const [showResults, setShowResults] = useState(false);
    const [isSearchUIActive, setIsSearchUIActive] = useState(false);
    const [hideInterestsCard, setHideInterestsCard] = useState(() => localStorage.getItem('hideInterestsCard') === 'true');
    const [showDismissInterestsModal, setShowDismissInterestsModal] = useState(false);
    const [visibleSuggestedFeedsCount, setVisibleSuggestedFeedsCount] = useState(6);
    const searchRef = useRef<HTMLDivElement>(null);
    const observerTarget = useRef<HTMLDivElement>(null);
    const searchInputRef = useRef<HTMLInputElement>(null);

    useDocumentTitle(t('nav.explore', 'Explore'));

    useEffect(() => {
        dispatch(fetchTrending());
        dispatch(fetchInterestsList());
        dispatch(fetchSelectedInterests());
        dispatch(fetchTrendingFeeds());
        dispatch(fetchSubscribedFeeds());
        dispatch(fetchFeedPostsStreaming({ feedId: 'discover', skip: 0, take: 10 }, () => {}, () => {}, () => {}) as any);
    }, [dispatch]);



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

    useEffect(() => {
        const handleClickOutside = (event: MouseEvent) => {
            if (searchRef.current && !searchRef.current.contains(event.target as Node)) {
                setShowResults(false);
            }
        };

        document.addEventListener('mousedown', handleClickOutside);
        return () => document.removeEventListener('mousedown', handleClickOutside);
    }, []);

    const handleResultClick = (result: any) => {
        if (result._type === 'feed') {
            navigate(getFeedRoute(result));
        } else {
            navigate(`/profile/${result.handle}`);
        }
        setSearchQuery('');
        setShowResults(false);
        setIsSearchUIActive(false);
    };

    const handleCancelSearch = () => {
        setIsSearchUIActive(false);
        setSearchQuery('');
        setResults([]);
        setShowResults(false);
    };

    const handleKeyDown = (e: React.KeyboardEvent) => {
        if (e.key === 'Enter' && searchQuery.trim()) {
            navigate(`/search?q=${encodeURIComponent(searchQuery)}`);
            setShowResults(false);
        }
    };

    const clearSearch = () => {
        setSearchQuery('');
        setResults([]);
        setShowResults(false);
        if (searchInputRef.current) searchInputRef.current.focus();
    };


    const handlePinToggle = async (e: React.MouseEvent, feed: Feed) => {
        e.stopPropagation();
        const key = feedActionKey(feed);
        if (feed.isPinned) {
            await dispatch(unpinFeed(key));
        } else {
            await dispatch(pinFeed(key));
        }
        dispatch(fetchSubscribedFeeds());
    };

    useEffect(() => {
        if (isSearchUIActive && searchInputRef.current) {
            searchInputRef.current.focus();
        }
    }, [isSearchUIActive]);

    useDocumentTitle(t('nav.explore'));

    return (
        <div className="min-h-screen border-r border-gray-200 dark:border-dark-border bg-white dark:bg-dark-bg">
                {/* Header */}
                <div className="sticky top-0 z-40 bg-white/95 dark:bg-dark-bg/95 backdrop-blur-md border-b border-gray-200 dark:border-dark-border p-4 flex items-center gap-4">
                    {!isSearchUIActive && (
                        <button
                            onClick={() => dispatch(openMobileMenu())}
                            className="lg:hidden p-2 hover:bg-gray-100 dark:hover:bg-dark-surface rounded-full flex-shrink-0"
                        >
                            <FiMenu size={24} className="text-gray-700 dark:text-dark-text" />
                        </button>
                    )}
                    <div className="relative group flex-1" ref={searchRef}>
                        <div className="relative flex items-center gap-3">
                            <div className="relative flex-1">
                                <FiSearch className="absolute left-4 top-1/2 -translate-y-1/2 text-gray-400 group-focus-within:text-primary-500 transition-colors" size={18} />
                                <input
                                    ref={searchInputRef}
                                    type="text"
                                    placeholder={t('explore.search_placeholder')}
                                    className="w-full bg-gray-100 dark:bg-dark-surface py-3 pl-12 pr-10 rounded-xl text-[15px] focus:bg-white dark:focus:bg-dark-bg border border-transparent focus:border-primary-500 outline-none transition-colors dark:text-dark-text"
                                    value={searchQuery}
                                    onChange={(e) => {
                                        setSearchQuery(e.target.value);
                                        setShowResults(true);
                                    }}
                                    onFocus={() => {
                                        setShowResults(true);
                                        setIsSearchUIActive(true);
                                    }}
                                    onKeyDown={handleKeyDown}
                                />
                                {searchQuery && (
                                    <button
                                        onClick={clearSearch}
                                        className="absolute right-3 top-1/2 transform -translate-y-1/2 text-gray-400 hover:text-gray-600 dark:hover:text-gray-200 p-1"
                                    >
                                        <FiX size={16} />
                                    </button>
                                )}
                            </div>
                            {isSearchUIActive && (
                                <button 
                                    onClick={handleCancelSearch}
                                    className="text-primary-500 font-medium hover:underline px-1"
                                >
                                    {t('common.cancel')}
                                </button>
                            )}
                        </div>

                        {/* Dropdown Results */}
                        {showResults && isSearchUIActive && (searchQuery.trim() || loading) && (
                            <div className="absolute top-full left-0 right-0 mt-2 bg-white dark:bg-dark-bg border border-gray-200 dark:border-dark-border rounded-xl shadow-xl z-50 overflow-hidden min-h-[100px] max-h-[80vh] flex flex-col">
                                <div className="p-3 border-b border-gray-100 dark:border-dark-border bg-gray-50/50 dark:bg-dark-surface/50">
                                    <p className="text-[15px] font-medium text-gray-900 dark:text-dark-text">
                                        {t('search.searching_for', { query: searchQuery })}
                                    </p>
                                </div>

                                <div className="overflow-y-auto flex-1">
                                    {loading ? (
                                        <div className="p-8 flex justify-center">
                                            <LoadingIndicator size="md" />
                                        </div>
                                    ) : results.length > 0 ? (
                                        <div className="py-2">
                                            {results.map((result) => (
                                                <button
                                                    key={result.id || result.handle}
                                                    onClick={() => handleResultClick(result)}
                                                    className="w-full flex items-center gap-3 px-4 py-3 hover:bg-gray-50 dark:hover:bg-dark-surface transition-colors text-left"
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
                                                        <p className="font-bold text-gray-900 dark:text-dark-text truncate">
                                                            {result._type === 'feed' ? result.name : (
                                                                <UserHoverCard user={result}>
                                                                    <span>{result.displayName}</span>
                                                                </UserHoverCard>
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
                                            ))}
                                        </div>
                                    ) : searchQuery.trim() ? (
                                        <div className="p-8 text-center text-gray-500 dark:text-dark-text-secondary cursor-pointer hover:bg-gray-50 dark:hover:bg-dark-surface"
                                            onClick={() => navigate(`/search?q=${encodeURIComponent(searchQuery)}`)}>
                                            <p className="font-medium text-primary-500">{t('search.goto_search', { query: searchQuery })}</p>
                                        </div>
                                    ) : null}
                                </div>
                            </div>
                        )}
                    </div>
                </div>

                {isSearchUIActive ? (
                    <div className="flex flex-col gap-6 p-4">
                        <section className="flex flex-col">
                            {searchQuery.trim() && (
                                <div className="mb-4">
                                    <h3 className="text-sm font-bold text-gray-500 dark:text-dark-text-secondary uppercase tracking-wider px-2">
                                        {t('search.searching_for', { query: searchQuery })}
                                    </h3>
                                </div>
                            )}

                            <div className="flex flex-col">
                                {loading ? (
                                    <div className="p-8 flex justify-center">
                                        <LoadingIndicator size="md" />
                                    </div>
                                ) : results.length > 0 ? (
                                    <div className="flex flex-col">
                                        {results.map((result) => (
                                            <button
                                                key={result.id || result.did || result.handle}
                                                onClick={() => handleResultClick(result)}
                                                className="w-full flex items-center gap-3 px-3 py-3 hover:bg-gray-50 dark:hover:bg-dark-surface transition-colors text-left border-b border-gray-100 dark:border-dark-border last:border-0"
                                            >
                                                {result._type === 'feed' ? (
                                                    <div className="w-12 h-12 rounded-lg bg-primary-100 dark:bg-primary-900/30 flex items-center justify-center text-primary-600 dark:text-primary-400 font-bold text-xl flex-shrink-0">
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
                                                                size="lg"
                                                            />
                                                        </div>
                                                    </UserHoverCard>
                                                )}
                                                <div className="flex-1 min-w-0">
                                                    <div className="flex items-center gap-1">
                                                        <p className="font-bold text-gray-900 dark:text-dark-text truncate">
                                                            {result._type === 'feed' ? result.name : (
                                                                <UserHoverCard user={result}>
                                                                    <span>{result.displayName}</span>
                                                                </UserHoverCard>
                                                            )}
                                                        </p>
                                                        {result.isVerified && <BsPatchCheckFill className="text-blue-500 flex-shrink-0" size={14} />}
                                                    </div>
                                                    <p className="text-[14px] text-gray-500 dark:text-dark-text-secondary truncate">
                                                        {result._type === 'feed' ? (
                                                            <>Feed · @{result.handle}</>
                                                        ) : (
                                                            <>@{result.handle}</>
                                                        )}
                                                    </p>
                                                    {result.bio && (
                                                        <p className="text-[14px] text-gray-600 dark:text-dark-text-secondary line-clamp-1 mt-0.5">
                                                            {result.bio}
                                                        </p>
                                                    )}
                                                </div>
                                                
                                                {result._type === 'user' && (currentUser?.id !== result.id) && (
                                                    <button 
                                                        onClick={(e) => {
                                                            e.stopPropagation();
                                                            // Optional: add follow toggle here if needed, but the card has it
                                                        }}
                                                        className={cn(
                                                            "px-4 py-1.5 rounded-full text-sm font-bold border",
                                                            result.isFollowing 
                                                                ? "border-gray-300 dark:border-dark-border text-gray-900 dark:text-dark-text"
                                                                : "bg-gray-900 dark:bg-white text-white dark:text-gray-900 border-transparent"
                                                        )}
                                                    >
                                                        {result.isFollowing ? t('profile.following') : t('profile.follow')}
                                                    </button>
                                                )}
                                            </button>
                                        ))}
                                    </div>
                                ) : searchQuery.trim() ? (
                                    <div className="p-12 text-center text-gray-500 dark:text-dark-text-secondary">
                                        <p>{t('search.no_results', { query: searchQuery })}</p>
                                    </div>
                                ) : (
                                    <div className="flex flex-col gap-6">
                                        <SuggestedUsersForExplore />
                                        <div className="p-12 text-center text-gray-500 dark:text-dark-text-secondary">
                                            <p>{t('common.start_typing')}</p>
                                        </div>
                                    </div>
                                )}
                                                     {/* 1. Your interests card */}
                                </div>
                            </section>
                        </div>
                    ) : (
                        <div className="w-full max-w-[600px] mx-auto pb-[100px] flex flex-col">
                             {/* 1. Your interests card */}
                             {!hideInterestsCard && (
                                 <div className="p-4 border-b border-[#c0ca98] dark:border-dark-border gap-3 flex flex-col relative bg-white dark:bg-dark-bg">
                                     <button
                                        aria-label="Hide this card"
                                        onClick={() => setShowDismissInterestsModal(true)}
                                        className="flex flex-row items-center justify-center bg-white dark:bg-dark-surface h-[33px] w-[33px] rounded-full absolute top-2 right-2 hover:bg-gray-100 dark:hover:bg-dark-surface/80 transition-colors z-20"
                                    >
                                        <div className="w-[17px] h-[17px] relative">
                                            <div className="absolute w-[18px] h-[18px] top-1/2 left-1/2 -translate-x-1/2 -translate-y-1/2">
                                                <svg fill="none" width="18" viewBox="0 0 24 24" height="18" className="text-[#526580] pointer-events-none">
                                                    <path fill="currentColor" fillRule="evenodd" clipRule="evenodd" d="M4.293 4.293a1 1 0 0 1 1.414 0L12 10.586l6.293-6.293a1 1 0 1 1 1.414 1.414L13.414 12l6.293 6.293a1 1 0 0 1-1.414 1.414L12 13.414l-6.293 6.293a1 1 0 0 1-1.414-1.414L10.586 12 4.293 5.707a1 1 0 0 1 0-1.414Z"></path>
                                                </svg>
                                            </div>
                                        </div>
                                    </button>

                                    <div className="flex flex-row gap-2 items-center">
                                        <svg fill="none" viewBox="0 0 24 24" width="20" height="20" className="text-black dark:text-white shrink-0">
                                            <path fill="currentColor" fillRule="evenodd" clipRule="evenodd" d="M7 3a1 1 0 0 1 1 1v2h2a1 1 0 1 1 0 2H8v2a1 1 0 1 1-2 0V8H4a1 1 0 0 1 0-2h2V4a1 1 0 0 1 1-1Zm6 4a4 4 0 1 1 8 0 4 4 0 0 1-8 0Zm4-2a2 2 0 1 0 0 4 2 2 0 0 0 0-4ZM3 14a1 1 0 0 1 1-1h6a1 1 0 0 1 1 1v6a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1v-6Zm2 1v4h4v-4H5Zm9.171-.829a1 1 0 0 1 1.415 0L17 15.585l1.414-1.414a1 1 0 1 1 1.414 1.414L18.414 17l1.414 1.414a1 1 0 0 1-1.414 1.414L17 18.414l-1.415 1.414a1 1 0 0 1-1.414-1.414l1.415-1.415-1.415-1.414a1 1 0 0 1 0-1.414Z"></path>
                                        </svg>
                                        <div className="text-[16.9px] leading-[22px] font-semibold tracking-[0.25px] text-black dark:text-white">
                                            Your interests
                                        </div>
                                    </div>

                                    <div className="flex flex-wrap gap-[6px]">
                                        {selectedInterests && selectedInterests.length > 0 ? (
                                            selectedInterests.map((tag) => (
                                                <div key={tag} className="flex justify-center items-center rounded-full bg-[#f9fafb] dark:bg-dark-surface px-4 h-8">
                                                    <span className="text-[13.1px] leading-[17px] tracking-[0.25px] text-[#232e3e] dark:text-dark-text">
                                                        {tag}
                                                    </span>
                                                </div>
                                            ))
                                        ) : (
                                            <div className="text-[13.1px] leading-[17px] tracking-[0.25px] text-gray-500 dark:text-dark-text-secondary italic">
                                                No interests selected yet
                                            </div>
                                        )}
                                    </div>

                                    <div className="text-[13.1px] leading-[17px] tracking-[0.25px] text-black dark:text-white">
                                        Your interests help us find what you like!
                                    </div>

                                    <button
                                        onClick={() => navigate('/settings/interests')}
                                        aria-label="Edit interests"
                                        className="flex flex-row items-center justify-center bg-[#006aff] hover:bg-[#005cd6] text-white rounded-full py-2 px-3.5 gap-[5px] transition-colors"
                                    >
                                        <span className="text-[13.1px] leading-[17px] font-medium tracking-[0.25px]">
                                            Edit interests
                                        </span>
                                    </button>
                                </div>
                            )}

                            {/* 2. Trending Section */}
                            <div className="flex flex-col pb-3 bg-white dark:bg-dark-bg">
                                <div className="flex flex-row items-center px-4 pt-6 pb-3 gap-1 bg-white dark:bg-dark-bg border-b border-[#dce2ea] dark:border-dark-border">
                                    <div className="z-20 w-5 h-5 -ml-0.5 flex items-center justify-center">
                                        <svg fill="none" width="20" viewBox="0 0 24 24" height="20" className="text-black dark:text-white">
                                            <path fill="currentColor" fillRule="evenodd" clipRule="evenodd" d="M15 7a1 1 0 0 1 1-1h5a1 1 0 0 1 1 1v5a1 1 0 1 1-2 0V9.414L14.414 15a2 2 0 0 1-2.828 0L9 12.414l-5.293 5.293a1 1 0 0 1-1.414-1.414L7.586 11a2 2 0 0 1 2.828 0L13 13.586 18.586 8H16a1 1 0 0 1-1-1Z"></path>
                                        </svg>
                                    </div>
                                    <div className="text-[16.9px] leading-[22px] font-semibold text-black dark:text-white tracking-[0.25px] flex-1">
                                        Trending
                                    </div>
                                    <button aria-label="Trending options" className="flex items-center justify-center bg-white dark:bg-dark-surface h-[33px] w-[33px] rounded-full hover:bg-gray-100 dark:hover:bg-dark-surface/80 transition-colors">
                                        <div className="w-[17px] h-[17px] relative">
                                            <div className="absolute w-[18px] h-[18px] top-1/2 left-1/2 -translate-x-1/2 -translate-y-1/2">
                                                <svg fill="none" width="18" viewBox="0 0 24 24" height="18" className="text-[#526580]">
                                                    <path fill="currentColor" fillRule="evenodd" clipRule="evenodd" d="M2 12a2 2 0 1 1 4 0 2 2 0 0 1-4 0Zm16 0a2 2 0 1 1 4 0 2 2 0 0 1-4 0Zm-6-2a2 2 0 1 0 0 4 2 2 0 0 0 0-4Z"></path>
                                                </svg>
                                            </div>
                                        </div>
                                    </button>
                                </div>

                                {/* Trending Topics List */}
                                {(topics.length > 0 ? topics.slice(0, 5) : [
                                    { id: '1', hashtag: "Russia strikes Kyiv's Northern Bridge", link: '/profile/did:plc:qrz3lhbyuxbeilrc5nekdqme/feed/51bb4d1b878e', description: 'Ukraine war latest: Germany supplies Kyiv with interceptors, air defense missiles in $1.5 billion aid package.', postsCount: '1.4K posts' },
                                    { id: '2', hashtag: 'Green Party Zionism motion vote', link: '/profile/did:plc:jfhpnnst6flqway4eaeqzj2a/feed/for-science', description: 'Party members debate and vote on motion regarding Middle East policy.', postsCount: '618 posts' },
                                    { id: '3', hashtag: 'Inktober 2026 day 6: ogre', link: '/profile/did:plc:y7crv2yh74s7qhmtx3mvbgv5/feed/art-new', description: 'Artists post ink drawings for the sixth prompt in the monthlong October challenge.', postsCount: '20.7K posts' },
                                    { id: '4', hashtag: 'Eva Marie Saint dies at 102', link: '/profile/did:plc:kkf4naxqmweop7dv4l2iqqf5/feed/verified-news', description: 'Oscar-winning actress known for On the Waterfront and North by Northwest passes away.', postsCount: '4.9K posts' },
                                    { id: '5', hashtag: 'Banned Books Week', link: '/profile/did:plc:z72i7hdynmk6r22z27h6tvur/feed/whats-hot', description: 'Readers share favorite challenged titles and push back against censorship.', postsCount: '1K posts' }
                                ]).map((item: any, index: number) => {
                                    const hashtagStr = item.hashtag || item.title || item.topic || '';
                                    const descStr = item.description || 'Recent discussions and trending activity on Bluesky.';
                                    const formatPostsCountLabel = (val: any): string => {
                                        if (val === undefined || val === null || val === '') return `${((index + 1) * 2.4).toFixed(1)}K posts`;
                                        const str = String(val).trim();
                                        if (str.toLowerCase().includes('post')) return str;
                                        const num = parseFloat(str.replace(/,/g, ''));
                                        if (isNaN(num)) return str;
                                        if (num >= 1000000) return `${(num / 1000000).toFixed(1).replace(/\.0$/, '')}M posts`;
                                        if (num >= 1000) return `${(num / 1000).toFixed(1).replace(/\.0$/, '')}K posts`;
                                        return `${num} posts`;
                                    };
                                    const postsLabel = formatPostsCountLabel(item.postsCount || item.count);

                                    // Use real Account avatars from redux, falling back to deterministic ui-avatars
                                    const avatarSeeds = [hashtagStr, hashtagStr + '1', hashtagStr + '2'];
                                    const avatarList = accounts.length >= 3
                                        ? accounts.slice(index % Math.max(accounts.length - 2, 1), (index % Math.max(accounts.length - 2, 1)) + 3).map((a: any) => (a.avatar && a.avatar.startsWith('http')) ? a.avatar : uiAvatar(a.displayName || a.handle || 'U'))
                                        : avatarSeeds.map(s => uiAvatar(s.slice(0, 2)));

                                    return (
                                        <div
                                            key={item.id || index}
                                            onClick={() => {
                                                const rawLink = item.link || item.uri;
                                                if (rawLink) {
                                                    if (rawLink.startsWith('/')) {
                                                        navigate(rawLink);
                                                        return;
                                                    }
                                                    if (rawLink.startsWith('at://')) {
                                                        navigate(getFeedRoute(rawLink));
                                                        return;
                                                    }
                                                    if (rawLink.startsWith('http://') || rawLink.startsWith('https://')) {
                                                        try {
                                                            const url = new URL(rawLink);
                                                            navigate(url.pathname);
                                                            return;
                                                        } catch (e) {}
                                                    }
                                                }
                                                if (hashtagStr.startsWith('#')) {
                                                    navigate(`/tag/${encodeURIComponent(hashtagStr.slice(1))}`);
                                                } else {
                                                    navigate(`/search?q=${encodeURIComponent(hashtagStr)}`);
                                                }
                                            }}
                                            className="flex flex-row items-center justify-start border-b border-[#dce2ea] dark:border-dark-border cursor-pointer hover:bg-[#eff2f6]/50 dark:hover:bg-dark-surface/50 transition-colors"
                                        >
                                            <div className="p-[12px_20px] w-full flex flex-row gap-2">
                                                <div className="text-[15px] leading-[20px] font-medium text-[#8798b0] tabular-nums">
                                                    {index + 1}.
                                                </div>

                                                <div className="flex-1 min-w-0 flex flex-col gap-[2px]">
                                                    <div className="text-[15px] leading-[20px] font-semibold text-black dark:text-white line-clamp-2">
                                                        {hashtagStr.replace('#', '')}
                                                    </div>

                                                    <div className="text-[13.1px] leading-[17px] text-[#405168] dark:text-dark-text-secondary line-clamp-2">
                                                        {descStr}
                                                    </div>

                                                    <div className="mt-[4px] flex flex-row gap-2 items-center">
                                                        <div className="flex flex-row" style={{ width: '56px' }}>
                                                            {avatarList.map((url, i) => (
                                                                <div
                                                                    key={i}
                                                                    className="w-6 h-6 rounded-full overflow-hidden border-2 border-white dark:border-dark-bg bg-[#e8edf3] flex-shrink-0"
                                                                    style={{ marginLeft: i === 0 ? 0 : '-8px', zIndex: 3 - i, position: 'relative' }}
                                                                >
                                                                    <img
                                                                        src={url}
                                                                        alt=""
                                                                        className="w-full h-full object-cover"
                                                                        onError={(e) => { (e.target as HTMLImageElement).src = uiAvatar(hashtagStr.slice(i, i + 2)); }}
                                                                    />
                                                                </div>
                                                            ))}
                                                        </div>

                                                        <div className="text-[13.1px] leading-[17px] text-[#405168] dark:text-dark-text-secondary min-w-0">
                                                            {postsLabel}
                                                        </div>
                                                    </div>
                                                </div>
                                            </div>
                                        </div>
                                    );
                                })}
                            </div>

                            {/* 3. Discover feeds Section */}
                            <div className="flex flex-col bg-white dark:bg-dark-bg border-t border-[#dce2ea] dark:border-dark-border">
                                <div className="flex flex-row items-center p-[24px_16px_12px] gap-1 bg-white dark:bg-dark-bg">
                                    <div className="z-20 w-5 h-5 -ml-0.5 flex items-center justify-center">
                                        <svg fill="none" width="20" viewBox="0 0 24 24" height="20" className="text-black dark:text-white">
                                            <path fill="currentColor" fillRule="evenodd" clipRule="evenodd" d="M4 5a1 1 0 0 0 0 2h16a1 1 0 1 0 0-2H4Zm0 12a1 1 0 1 0 0 2h3a1 1 0 1 0 0-2H4Zm-1-5a1 1 0 0 1 1-1h5a1 1 0 1 1 0 2H4a1 1 0 0 1-1-1Zm14-3a1 1 0 0 1 .92.606l1.342 3.132 3.132 1.343a1 1 0 0 1 0 1.838l-3.132 1.343-1.343 3.132a1 1 0 0 1-1.838 0l-1.343-3.132-3.132-1.343a1 1 0 0 1 0-1.838l3.132-1.343 1.343-3.132A1 1 0 0 1 17 9Zm0 3.539-.58 1.355a1 1 0 0 1-.526.525L14.539 15l1.355.58a1 1 0 0 1 .525.526L17 17.461l.58-1.355a1 1 0 0 1 .526-.525L19.461 15l-1.355-.58a1 1 0 0 1-.525-.526L17 12.539Z"></path>
                                        </svg>
                                    </div>
                                    <div className="text-[16.9px] leading-[22px] font-semibold text-black dark:text-white tracking-[0.25px] flex-1">
                                        Discover feeds
                                    </div>
                                    <button 
                                        aria-label="Search for more feeds"
                                        onClick={() => setIsSearchUIActive(true)}
                                        className="flex flex-row items-center justify-center bg-white dark:bg-dark-surface h-[33px] w-[33px] rounded-full hover:bg-gray-100 dark:hover:bg-dark-surface/80 transition-colors"
                                    >
                                        <div className="w-[17px] h-[17px] relative">
                                            <div className="absolute w-[24px] h-[24px] top-1/2 left-1/2 -translate-x-1/2 -translate-y-1/2">
                                                <svg fill="none" width="24" viewBox="0 0 24 24" height="24" className="text-[#526580] pointer-events-none">
                                                    <path fill="currentColor" fillRule="evenodd" clipRule="evenodd" d="M11 5a6 6 0 1 0 0 12 6 6 0 0 0 0-12Zm-8 6a8 8 0 1 1 14.32 4.906l3.387 3.387a1 1 0 0 1-1.414 1.414l-3.387-3.387A8 8 0 0 1 3 11Z"></path>
                                                </svg>
                                            </div>
                                        </div>
                                    </button>
                                </div>

                                {/* Feed Items */}
                                {(() => {
                                    const rawFeeds = (trendingFeeds && trendingFeeds.length > 0 ? trendingFeeds : feeds) || [];
                                    const fallbackFeeds = [
                                        { uri: 'at://did:plc:z72i7hdynmk6r22z27h6tvur/app.bsky.feed.generator/whats-hot', name: 'What\'s Hot 🔥', handle: 'bsky.app', description: 'The most popular posts across Bluesky right now.', followersCount: 15200, avatar: 'https://images.unsplash.com/photo-1579783902614-a3fb3927b675?auto=format&fit=crop&w=80&q=80' },
                                        { uri: '1', name: 'SciArt 🐡', handle: 'flyingtrilobite.com', description: '🔸The intersection of art + science\n🔸Science communication across visual art disciplines\n🔸Medical illustration, paleoart, fine art, bioart, webcomics +more', followersCount: 5043, avatar: 'https://images.unsplash.com/photo-1579783902614-a3fb3927b675?auto=format&fit=crop&w=80&q=80' },
                                        { uri: '2', name: '#Housing+', handle: 'fema.monster', description: '#Housing+ is a place that includes many aspects of housing--tenant rights, YIMBY, zoning, rent control, gentrification, and the unhoused.', followersCount: 88, avatar: 'https://images.unsplash.com/photo-1560518883-ce09059eeffa?auto=format&fit=crop&w=80&q=80' },
                                        { uri: '3', name: 'NFL+', handle: 'parkermolloy.com', description: 'Football talk on Bluesky.', followersCount: 7598, avatar: 'https://images.unsplash.com/photo-1566577739112-5180d4bf9390?auto=format&fit=crop&w=80&q=80' },
                                        { uri: '4', name: 'MySky', handle: 'mysky.social', description: 'Own your algorithm. A personalized feed with a control panel.', followersCount: 130, avatar: 'https://images.unsplash.com/photo-1618005182384-a83a8bd57fbe?auto=format&fit=crop&w=80&q=80' },
                                        { uri: '5', name: 'Science 🔬', handle: 'skyfeed.app', description: 'Latest research, discoveries, papers, and science discussion.', followersCount: 12400, avatar: 'https://images.unsplash.com/photo-1507668077129-56e32842fceb?auto=format&fit=crop&w=80&q=80' },
                                        { uri: '6', name: 'Art & Illustration 🎨', handle: 'artsky.social', description: 'Digital art, traditional illustration, concept design, and creative showcases.', followersCount: 24100, avatar: 'https://images.unsplash.com/photo-1541701494587-cb58502866ab?auto=format&fit=crop&w=80&q=80' },
                                        { uri: '7', name: 'Tech & Code 💻', handle: 'devsky.app', description: 'Software engineering, web development, AI, and open-source projects.', followersCount: 18900, avatar: 'https://images.unsplash.com/photo-1526374965328-7f61d4dc18c5?auto=format&fit=crop&w=80&q=80' },
                                        { uri: '8', name: 'BookSky 📚', handle: 'booksinwales.bsky.social', description: 'Book reviews, literature recommendations, and author discussions.', followersCount: 9300, avatar: 'https://images.unsplash.com/photo-1495446815901-a7297e633e8d?auto=format&fit=crop&w=80&q=80' },
                                        { uri: '9', name: 'Gaming 🎮', handle: 'gamesky.social', description: 'Video games, indie dev updates, esport highlights, and gaming culture.', followersCount: 16500, avatar: 'https://images.unsplash.com/photo-1538481199705-c710c4e965fc?auto=format&fit=crop&w=80&q=80' },
                                        { uri: '10', name: 'News & Politics 📰', handle: 'verified-news.bsky.social', description: 'Breaking news, investigative journalism, and international headlines.', followersCount: 31200, avatar: 'https://images.unsplash.com/photo-1504711434969-e33886168f5c?auto=format&fit=crop&w=80&q=80' },
                                        { uri: '11', name: 'Photography 📷', handle: 'photosky.social', description: 'Landscape, portrait, street, and nature photography from around the world.', followersCount: 20500, avatar: 'https://images.unsplash.com/photo-1452587925148-ce544e77e70d?auto=format&fit=crop&w=80&q=80' },
                                        { uri: '12', name: 'Film & Cinema 🎬', handle: 'moviesky.social', description: 'Movie reviews, film analysis, festival coverage, and cinema chat.', followersCount: 8900, avatar: 'https://images.unsplash.com/photo-1489599849927-2ee91cede3ba?auto=format&fit=crop&w=80&q=80' },
                                        { uri: '13', name: 'Music & Audio 🎵', handle: 'musicsky.social', description: 'Track releases, concert photos, indie musicians, and playlist sharing.', followersCount: 14200, avatar: 'https://images.unsplash.com/photo-1511671782779-c97d3d27a1d4?auto=format&fit=crop&w=80&q=80' },
                                        { uri: '14', name: 'Food & Cooking 🍳', handle: 'foodsky.social', description: 'Recipes, culinary art, restaurant reviews, and home cooking tips.', followersCount: 11800, avatar: 'https://images.unsplash.com/photo-1555396273-367ea4eb4db5?auto=format&fit=crop&w=80&q=80' },
                                    ];

                                    const existingKeys = new Set(rawFeeds.map((f: any) => f.uri || f.name));
                                    const extraFeeds = fallbackFeeds.filter(f => !existingKeys.has(f.uri) && !existingKeys.has(f.name));
                                    const allFeedsList = [...rawFeeds, ...extraFeeds];
                                    const displayedFeeds = allFeedsList.slice(0, visibleSuggestedFeedsCount);
                                    const hasMoreFeeds = visibleSuggestedFeedsCount < allFeedsList.length;

                                    return (
                                        <>
                                            {displayedFeeds.map((feed: any) => (
                                                <div key={feed.uri || feed.name} className="border-t border-[#dce2ea] dark:border-dark-border p-4">
                                                    <div
                                                        onClick={() => navigate(getFeedRoute(feed))}
                                                        className="flex flex-col items-center justify-start cursor-pointer group"
                                                    >
                                                        <div className="w-full flex flex-col gap-2">
                                                            <div className="flex flex-row items-center gap-2">
                                                                <div className="w-10 h-10 rounded-lg overflow-hidden bg-[#f9fafb] dark:bg-dark-surface shrink-0 relative">
                                                                    <img
                                                                        src={feed.avatarUrl || feed.avatar || `https://ui-avatars.com/api/?name=${encodeURIComponent(feed.name)}&background=random`}
                                                                        alt=""
                                                                        className="w-full h-full object-cover"
                                                                    />
                                                                    <div className="absolute inset-0 border border-[#dce2ea] dark:border-dark-border rounded-lg opacity-60 pointer-events-none" />
                                                                </div>

                                                                <div className="flex-1 min-w-0">
                                                                    <div className="text-[15px] leading-[20px] font-semibold text-black dark:text-white truncate">
                                                                        {feed.name}
                                                                    </div>
                                                                    <div className="text-[13.1px] leading-[17px] text-[#405168] dark:text-dark-text-secondary truncate">
                                                                        Feed by @{feed.handle || feed.creator?.handle}
                                                                    </div>
                                                                </div>

                                                                <button
                                                                    onClick={(e) => handlePinToggle(e, feed)}
                                                                    className={cn(
                                                                        "flex flex-row items-center justify-center rounded-full px-[14px] py-2 gap-[5px] text-[13.1px] font-medium leading-[17px] transition-colors",
                                                                        feed.isPinned
                                                                            ? "bg-gray-100 dark:bg-dark-surface text-gray-900 dark:text-white border border-[#dce2ea] dark:border-dark-border"
                                                                            : "bg-[#006aff] hover:bg-[#005cd6] text-white"
                                                                    )}
                                                                >
                                                                    <div className="z-20 w-[17px] h-[17px] -ml-[2px] -mr-[2px] relative">
                                                                        <div className="absolute w-[18px] h-[18px] top-1/2 left-1/2 -translate-x-1/2 -translate-y-1/2">
                                                                            <svg fill="none" width="18" viewBox="0 0 24 24" height="18" className="text-white pointer-events-none">
                                                                                <path fill="currentColor" fillRule="evenodd" clipRule="evenodd" d="M6.5 3a1 1 0 0 1 1-1h9a1 1 0 0 1 1 1v3.997a6.25 6.25 0 0 0 1.83 4.42l.377.376A1 1 0 0 1 20 12.5V15a1 1 0 0 1-1 1h-6v5a1 1 0 1 1-2 0v-5H5a1 1 0 0 1-1-1v-2.5a1 1 0 0 1 .293-.707l.376-.377A6.25 6.25 0 0 0 6.5 6.996V3.001Zm2 1v2.997a8.25 8.25 0 0 1-2.416 5.834L6 12.914V14h12v-1.086l-.084-.083A8.25 8.25 0 0 1 15.5 6.997V4h-7Z"></path>
                                                                            </svg>
                                                                        </div>
                                                                    </div>
                                                                    <span>{feed.isPinned ? t('feeds.pinned') : 'Pin feed'}</span>
                                                                </button>
                                                            </div>

                                                            <div className="text-[13.1px] leading-[17px] text-black dark:text-white whitespace-pre-line">
                                                                {feed.description}
                                                            </div>

                                                            <div className="text-[13.1px] leading-[17px] font-semibold text-[#405168] dark:text-dark-text-secondary">
                                                                Liked by {(feed.followersCount || feed.likeCount || 5043).toLocaleString()} users
                                                            </div>
                                                        </div>
                                                    </div>
                                                </div>
                                            ))}

                                            {hasMoreFeeds && (
                                                <div className="border-t border-[#dce2ea] dark:border-dark-border">
                                                    <button
                                                        type="button"
                                                        aria-label="Load more"
                                                        onClick={() => setVisibleSuggestedFeedsCount(prev => prev + 4)}
                                                        className="w-full flex flex-row items-center justify-center p-[12px_16px] gap-2 hover:bg-gray-50 dark:hover:bg-dark-surface/50 transition-colors"
                                                    >
                                                        <span className="text-[13.1px] leading-[17px] text-black dark:text-white font-medium">
                                                            Load more suggested feeds
                                                        </span>
                                                        <svg fill="none" viewBox="0 0 24 24" width="16" height="16" className="text-[#405168]">
                                                            <path fill="currentColor" fillRule="evenodd" clipRule="evenodd" d="M3.293 8.293a1 1 0 0 1 1.414 0L12 15.586l7.293-7.293a1 1 0 1 1 1.414 1.414l-8 8a1 1 0 0 1-1.414 0l-8-8a1 1 0 0 1 0-1.414Z"></path>
                                                        </svg>
                                                    </button>
                                                </div>
                                            )}
                                        </>
                                    );
                                })()}
                            </div>

                            {/* 4. Suggested Accounts Section */}
                            <SuggestedUsersForExplore />

                            {/* 5. Starter Packs Section */}
                            <StarterPacksExploreSection />

                            {/* 6. Featured Feeds Section below Starter Packs (Loads more FEEDS on scroll, max 8 posts per feed) */}
                            <ExploreFeedSection extraFeeds={trendingFeeds && trendingFeeds.length > 0 ? trendingFeeds : feeds} />
                        </div>
                    )}

                {/* Dismiss Interests Confirmation Modal */}
                {showDismissInterestsModal && (
                    <div className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-black/50 backdrop-blur-sm animate-fadeIn">
                        <div
                            role="dialog"
                            aria-labelledby="dismiss-interests-title"
                            aria-describedby="dismiss-interests-desc"
                            className="w-full max-w-[320px] bg-white dark:bg-dark-bg border border-[#c0cad8] dark:border-dark-border rounded-[36px] p-6 shadow-[0_0_30px_rgba(0,0,0,0.1)] animate-zoomIn flex flex-col"
                        >
                            <div className="pb-2">
                                <h3
                                    id="dismiss-interests-title"
                                    className="text-[20.6px] font-semibold text-black dark:text-white leading-[27px] tracking-[0.25px] pb-1"
                                >
                                    Dismiss interests
                                </h3>
                                <p
                                    id="dismiss-interests-desc"
                                    className="text-[15px] text-[#232e3e] dark:text-dark-text-secondary leading-[20px] tracking-[0.25px] pb-4"
                                >
                                    You can adjust your interests at any time from "Content and media" settings.
                                </p>
                            </div>
                            <div className="w-full flex flex-col gap-2">
                                <button
                                    data-testid="confirmBtn"
                                    type="button"
                                    onClick={() => {
                                        localStorage.setItem('hideInterestsCard', 'true');
                                        setHideInterestsCard(true);
                                        setShowDismissInterestsModal(false);
                                    }}
                                    className="w-full flex items-center justify-center bg-[#006aff] hover:bg-[#005cd6] text-white rounded-full py-3 px-6 text-[15px] font-medium tracking-[0.25px] transition-colors"
                                >
                                    OK
                                </button>
                                <button
                                    type="button"
                                    onClick={() => setShowDismissInterestsModal(false)}
                                    className="w-full flex items-center justify-center bg-[#eff2f6] dark:bg-dark-surface hover:bg-gray-200 dark:hover:bg-dark-surface/80 text-[#405168] dark:text-dark-text rounded-full py-3 px-6 text-[15px] font-medium tracking-[0.25px] transition-colors"
                                >
                                    Cancel
                                </button>
                            </div>
                        </div>
                    </div>
                )}
            </div>
    );
};

export default ExplorePage;
