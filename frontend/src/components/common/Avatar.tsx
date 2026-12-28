import React, { useState, useEffect } from 'react';
import { AvatarProps } from '../../types';
import { cn } from '../../utils/classNames';
import { API_BASE_URL } from '../../constants';

const Avatar: React.FC<AvatarProps> = ({
    src,
    alt,
    size = 'md',
    online = false,
    hasBorder = true,
    borderColor,
    isLive = false,
    className,
}) => {
    const [hasError, setHasError] = useState(false);
    const sizeStyles = {
        xs: 'w-6 h-6',
        sm: 'w-8 h-8',
        md: 'w-10 h-10',
        lg: 'w-12 h-12',
        xl: 'w-16 h-16',
        '2xl': 'w-24 h-24 lg:w-32 lg:h-32',
    };

    const isNumericSize = typeof size === 'number';
    const computedSizeStyle = isNumericSize ? { width: size, height: size } : {};
    const sizeClassName = isNumericSize ? '' : sizeStyles[size as keyof typeof sizeStyles];

    const onlineIndicatorSize = {
        xs: 'w-1.5 h-1.5',
        sm: 'w-2 h-2',
        md: 'w-2.5 h-2.5',
        lg: 'w-3 h-3',
        xl: 'w-4 h-4',
        '2xl': 'w-6 h-6',
    };

    // Add cache-busting for Bluesky CDN URLs by extracting hash from URL
    const getCacheBustingSrc = (originalSrc?: string): string | undefined => {
        if (!originalSrc) return originalSrc;
        
        // If it's a Bluesky CDN URL, extract the hash portion to use as cache key
        if (originalSrc.includes('cdn.bsky.app') || originalSrc.includes('bsky.social')) {
            // Extract the hash portion (e.g., bafkreiaz6t...) from the URL
            const hashMatch = originalSrc.match(/\/([a-z0-9]+)@jpeg|\/([a-z0-9]+)@png|\/([a-z0-9]+)$/);
            if (hashMatch) {
                const separator = originalSrc.includes('?') ? '&' : '?';
                // The hash itself changes with each new image, so use it as cache key
                const hash = hashMatch[1] || hashMatch[2] || hashMatch[3];
                return `${originalSrc}${separator}_=${hash.slice(-8)}`;
            }
        }
        
        return originalSrc;
    };

    const baseSrc = src?.startsWith('/') ? `${API_BASE_URL.replace('/api', '')}${src}` : src;
    const computedSrc = getCacheBustingSrc(baseSrc);

    useEffect(() => {
        setHasError(false);
    }, [src]);


    const showLivePill = isLive && size !== 'xs' && size !== 'sm' && (typeof size !== 'number' || size >= 36);

    return (
        <div
            className={cn(
                'relative inline-block rounded-full',
                isLive && 'ring-2 ring-[#E11D48] ring-offset-2 ring-offset-white dark:ring-offset-dark-bg'
            )}
        >
            {src && !hasError ? (
                <img
                    src={computedSrc}
                    alt={alt}
                    onError={() => setHasError(true)}
                    className={cn(
                        sizeClassName,
                        'rounded-full object-cover',
                        hasBorder && !isLive && (borderColor || 'border-2 border-white dark:border-dark-bg'),
                        className
                    )}
                    style={computedSizeStyle}
                    referrerPolicy="no-referrer"
                    loading="lazy"
                />
            ) : (
                <div
                    className={cn(
                        sizeClassName,
                        'rounded-full bg-gray-100 dark:bg-dark-surface-hover flex items-center justify-center text-gray-400 dark:text-dark-text-secondary',
                        hasBorder && !isLive && (borderColor || 'border-2 border-white dark:border-dark-bg'),
                        className
                    )}
                    style={computedSizeStyle}
                >
                    <svg 
                        viewBox="0 0 24 24" 
                        fill="currentColor" 
                        className={cn(
                            size === 'xs' || size === 'sm' ? 'w-4 h-4' : 'w-1/2 h-1/2'
                        )}
                    >
                        <path d="M12 12c2.21 0 4-1.79 4-4s-1.79-4-4-4-4 1.79-4 4 1.79 4 4 4zm0 2c-2.67 0-8 1.34-8 4v2h16v-2c0-2.66-5.33-4-8-4z" />
                    </svg>
                </div>
            )}
            {showLivePill && (
                <span
                    className={cn(
                        'absolute left-1/2 -translate-x-1/2 -bottom-1.5 z-10',
                        'rounded-[4px] bg-[#E11D48] text-white font-bold uppercase tracking-wider leading-none',
                        'border-2 border-white dark:border-dark-bg shadow-sm select-none whitespace-nowrap',
                        size === '2xl' || (typeof size === 'number' && size >= 80)
                            ? 'text-[10px] px-2 py-[3px]'
                            : 'text-[9px] px-1.5 py-[2px]'
                    )}
                >
                    LIVE
                </span>
            )}
            {online && !isLive && (
                <span
                    className={cn(
                        typeof size === 'number' ? 'w-2.5 h-2.5' : onlineIndicatorSize[size as keyof typeof onlineIndicatorSize],
                        'absolute bottom-0 right-0 bg-green-500 rounded-full border-2 border-white dark:border-dark-bg'
                    )}
                />
            )}
        </div>
    );
};

export default Avatar;
