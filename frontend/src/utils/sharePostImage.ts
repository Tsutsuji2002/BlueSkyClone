import { Post } from '../types';
import { API_BASE_URL } from '../constants';

export type ShareImageTheme = 'day' | 'night';
export type ShareImageLayout = 'card' | 'story';

function hasNoUnauthenticatedLabel(labels: unknown): boolean {
    if (!Array.isArray(labels)) return false;
    return labels.some((label) => {
        if (typeof label === 'string') return label.toLowerCase() === '!no-unauthenticated';
        if (label && typeof label === 'object' && 'val' in label) {
            return String((label as { val?: unknown }).val || '').toLowerCase() === '!no-unauthenticated';
        }
        return false;
    });
}

/**
 * Matches real Bluesky v1.139.1: disallow "As image" when the post or author opts out
 * of logged-out visibility via the `!no-unauthenticated` label.
 */
export function canSharePostAsImage(post?: Post | null): boolean {
    if (!post) return false;
    const postLabels = (post as Post & { labels?: unknown }).labels;
    const authorLabels = post.author?.labels;
    return !hasNoUnauthenticatedLabel(postLabels) && !hasNoUnauthenticatedLabel(authorLabels);
}

const CANVAS_WIDTH = 640;
const STORY_MIN_HEIGHT = 1138; // 9:16 vertical canvas matching Instagram Story export
const EXPORT_SCALE = 2; // 1280px wide crisp PNG
const STORY_PAD_X = 44;
const CARD_ONLY_PAD = 0;
const CARD_PAD = 28;
const FONT_FAMILY =
    'system-ui, -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, Helvetica, Arial, sans-serif';

// Official Bluesky butterfly mark path (viewBox 0 0 600 530)
const BSKY_BUTTERFLY_PATH =
    'M135.72 44.03C202.216 93.951 273.74 195.17 300 249.49c26.262-54.316 97.782-155.54 164.28-205.46C512.26 8.009 590-19.862 590 68.825c0 17.712-10.155 148.79-16.111 170.07-20.703 73.984-96.144 92.854-163.25 81.433 117.3 19.964 147.14 86.092 82.697 152.22-122.39 125.59-175.91-31.511-189.63-71.766-2.514-7.379-3.697-10.832-3.708-7.896-.011-2.936-1.194.517-3.708 7.896-13.714 40.255-67.233 197.36-189.63 71.766-64.444-66.128-34.605-132.26 82.697-152.22-67.108 11.421-142.55-7.45-163.25-81.433C20.15 217.613 10 86.535 10 68.825c0-88.687 77.742-60.816 125.72-24.795z';

interface StyledToken {
    text: string;
    isAccent: boolean;
}

interface MediaAsset {
    img: HTMLImageElement;
    isVideoThumb: boolean;
}

interface ThemePalette {
    cardBg: string;
    cardBorder: string;
    cardShadow: string;
    textPrimary: string;
    textSecondary: string;
    accent: string;
    divider: string;
    quoteBg: string;
    quoteBorder: string;
    brandColor: string;
    footerText: string;
    avatarFallbackBg: string;
}

const PALETTES: Record<ShareImageTheme, ThemePalette> = {
    day: {
        cardBg: '#FFFFFF',
        cardBorder: 'rgba(15, 23, 42, 0.08)',
        cardShadow: 'rgba(15, 23, 42, 0.16)',
        textPrimary: '#0F172A',
        textSecondary: '#475569',
        accent: '#006AFF',
        divider: '#E2E8F0',
        quoteBg: '#F8FAFC',
        quoteBorder: '#E2E8F0',
        brandColor: 'rgba(255, 255, 255, 0.96)',
        footerText: 'rgba(255, 255, 255, 0.85)',
        avatarFallbackBg: '#006AFF',
    },
    night: {
        cardBg: '#141D2B',
        cardBorder: 'rgba(148, 163, 184, 0.18)',
        cardShadow: 'rgba(0, 0, 0, 0.45)',
        textPrimary: '#F8FAFC',
        textSecondary: '#94A3B8',
        accent: '#38BDF8',
        divider: 'rgba(148, 163, 184, 0.18)',
        quoteBg: '#0F172A',
        quoteBorder: 'rgba(148, 163, 184, 0.22)',
        brandColor: 'rgba(248, 250, 252, 0.95)',
        footerText: 'rgba(226, 232, 240, 0.78)',
        avatarFallbackBg: '#1D4ED8',
    },
};

function resolveAssetUrl(rawUrl: string): string {
    if (!rawUrl) return rawUrl;
    if (rawUrl.startsWith('http://') || rawUrl.startsWith('https://') || rawUrl.startsWith('data:') || rawUrl.startsWith('blob:')) {
        return rawUrl;
    }
    const base = API_BASE_URL.replace(/\/api\/?$/, '');
    return `${base}${rawUrl.startsWith('/') ? '' : '/'}${rawUrl}`;
}

function tryLoadImage(src: string, timeoutMs = 6000): Promise<HTMLImageElement | null> {
    return new Promise((resolve) => {
        const img = new Image();
        img.crossOrigin = 'anonymous';
        const timer = window.setTimeout(() => {
            img.onload = null;
            img.onerror = null;
            resolve(null);
        }, timeoutMs);

        img.onload = () => {
            window.clearTimeout(timer);
            resolve(img.naturalWidth > 0 ? img : null);
        };
        img.onerror = () => {
            window.clearTimeout(timer);
            resolve(null);
        };
        img.src = src;
    });
}

async function loadCorsSafeImage(rawUrl?: string): Promise<HTMLImageElement | null> {
    if (!rawUrl) return null;
    const url = resolveAssetUrl(rawUrl);
    if (!url || /\.m3u8(\?|$)/i.test(url) || /\.mp4(\?|$)/i.test(url)) {
        return null;
    }

    if (url.startsWith('data:') || url.startsWith('blob:') || url.startsWith(window.location.origin)) {
        return tryLoadImage(url);
    }

    // Attempt direct CORS load first, then fall back to backend proxy to prevent canvas tainting
    const direct = await tryLoadImage(url, 4500);
    if (direct) return direct;

    const proxyUrl = `${API_BASE_URL.replace(/\/$/, '')}/media/download?url=${encodeURIComponent(url)}`;
    return tryLoadImage(proxyUrl, 7000);
}

function drawRoundedRect(
    ctx: CanvasRenderingContext2D,
    x: number,
    y: number,
    w: number,
    h: number,
    r: number
) {
    const radius = Math.min(r, w / 2, h / 2);
    ctx.beginPath();
    ctx.moveTo(x + radius, y);
    ctx.arcTo(x + w, y, x + w, y + h, radius);
    ctx.arcTo(x + w, y + h, x, y + h, radius);
    ctx.arcTo(x, y + h, x, y, radius);
    ctx.arcTo(x, y, x + w, y, radius);
    ctx.closePath();
}

function drawImageCover(
    ctx: CanvasRenderingContext2D,
    img: HTMLImageElement,
    x: number,
    y: number,
    w: number,
    h: number,
    radius = 0
) {
    ctx.save();
    if (radius > 0) {
        drawRoundedRect(ctx, x, y, w, h, radius);
        ctx.clip();
    } else {
        ctx.beginPath();
        ctx.rect(x, y, w, h);
        ctx.clip();
    }

    const imgRatio = img.naturalWidth / img.naturalHeight;
    const boxRatio = w / h;
    let drawW = w;
    let drawH = h;
    let offsetX = x;
    let offsetY = y;

    if (imgRatio > boxRatio) {
        drawW = h * imgRatio;
        offsetX = x - (drawW - w) / 2;
    } else {
        drawH = w / imgRatio;
        offsetY = y - (drawH - h) / 2;
    }

    ctx.drawImage(img, offsetX, offsetY, drawW, drawH);
    ctx.restore();
}

function tokenizeLine(line: string): StyledToken[] {
    const regex = /(https?:\/\/[^\s]+|@[a-zA-Z0-9._-]+|#[a-zA-Z0-9_]+)/g;
    const tokens: StyledToken[] = [];
    let lastIndex = 0;
    let match: RegExpExecArray | null;

    while ((match = regex.exec(line)) !== null) {
        if (match.index > lastIndex) {
            tokens.push({ text: line.slice(lastIndex, match.index), isAccent: false });
        }
        tokens.push({ text: match[0], isAccent: true });
        lastIndex = match.index + match[0].length;
    }

    if (lastIndex < line.length) {
        tokens.push({ text: line.slice(lastIndex), isAccent: false });
    }
    return tokens;
}

function wrapStyledText(
    ctx: CanvasRenderingContext2D,
    text: string,
    maxWidth: number,
    maxLines = 16
): StyledToken[][] {
    if (!text) return [];
    const paragraphs = text.replace(/\r\n/g, '\n').split('\n');
    const lines: StyledToken[][] = [];

    for (const para of paragraphs) {
        if (lines.length >= maxLines) break;
        if (para.trim() === '') {
            lines.push([]);
            continue;
        }

        const rawTokens = tokenizeLine(para);
        const wordTokens: StyledToken[] = [];
        for (const tok of rawTokens) {
            const parts = tok.text.split(/(\s+)/);
            for (const part of parts) {
                if (part.length > 0) {
                    wordTokens.push({ text: part, isAccent: tok.isAccent });
                }
            }
        }

        let currentLine: StyledToken[] = [];
        let currentWidth = 0;

        for (const token of wordTokens) {
            const tokenWidth = ctx.measureText(token.text).width;
            const isWhitespace = /^\s+$/.test(token.text);

            if (currentLine.length === 0 && isWhitespace) {
                continue;
            }

            if (currentWidth + tokenWidth > maxWidth && currentLine.length > 0) {
                lines.push(currentLine);
                if (lines.length >= maxLines) break;
                if (isWhitespace) {
                    currentLine = [];
                    currentWidth = 0;
                    continue;
                }
                currentLine = [token];
                currentWidth = tokenWidth;
            } else {
                currentLine.push(token);
                currentWidth += tokenWidth;
            }
        }

        if (currentLine.length > 0 && lines.length < maxLines) {
            lines.push(currentLine);
        }
    }

    if (lines.length === maxLines && paragraphs.join('').length > 0) {
        const last = lines[lines.length - 1];
        if (last.length > 0) {
            const tail = last[last.length - 1];
            if (!tail.text.endsWith('…')) {
                last[last.length - 1] = { ...tail, text: tail.text.trimEnd() + '…' };
            }
        }
    }

    return lines;
}

function drawSkyBackdrop(
    ctx: CanvasRenderingContext2D,
    width: number,
    height: number,
    theme: ShareImageTheme
) {
    if (theme === 'day') {
        const grad = ctx.createLinearGradient(0, 0, 0, height);
        grad.addColorStop(0, '#006AFF');
        grad.addColorStop(0.42, '#4EA4FF');
        grad.addColorStop(0.78, '#9FD1FF');
        grad.addColorStop(1, '#DCEEFF');
        ctx.fillStyle = grad;
        ctx.fillRect(0, 0, width, height);

        // Soft sunlit glow
        const sun = ctx.createRadialGradient(width * 0.85, height * 0.08, 20, width * 0.85, height * 0.08, width * 0.7);
        sun.addColorStop(0, 'rgba(255, 255, 255, 0.45)');
        sun.addColorStop(1, 'rgba(255, 255, 255, 0)');
        ctx.fillStyle = sun;
        ctx.fillRect(0, 0, width, height);

        // Subtle soft cloud wisps
        const drawCloud = (cx: number, cy: number, rx: number, ry: number, alpha: number) => {
            ctx.save();
            ctx.fillStyle = `rgba(255, 255, 255, ${alpha})`;
            ctx.beginPath();
            ctx.ellipse(cx, cy, rx, ry, 0, 0, Math.PI * 2);
            ctx.fill();
            ctx.restore();
        };
        drawCloud(width * 0.14, height * 0.12, 130, 44, 0.22);
        drawCloud(width * 0.24, height * 0.11, 90, 36, 0.18);
        drawCloud(width * 0.86, height * 0.88, 170, 56, 0.28);
        drawCloud(width * 0.18, height * 0.94, 150, 48, 0.26);
    } else {
        const grad = ctx.createLinearGradient(0, 0, 0, height);
        grad.addColorStop(0, '#070B14');
        grad.addColorStop(0.5, '#0F1D3A');
        grad.addColorStop(1, '#1A3061');
        ctx.fillStyle = grad;
        ctx.fillRect(0, 0, width, height);

        // Soft moonlight halo
        const glow = ctx.createRadialGradient(width * 0.18, height * 0.1, 10, width * 0.18, height * 0.1, width * 0.65);
        glow.addColorStop(0, 'rgba(56, 189, 248, 0.18)');
        glow.addColorStop(1, 'rgba(56, 189, 248, 0)');
        ctx.fillStyle = glow;
        ctx.fillRect(0, 0, width, height);

        // Deterministic subtle stars
        let seed = 42;
        const rand = () => {
            seed = (seed * 1664525 + 1013904223) % 4294967296;
            return seed / 4294967296;
        };
        for (let i = 0; i < 42; i++) {
            const sx = rand() * width;
            const sy = rand() * height;
            const sr = 0.8 + rand() * 1.5;
            const alpha = 0.2 + rand() * 0.55;
            ctx.fillStyle = `rgba(241, 245, 249, ${alpha.toFixed(2)})`;
            ctx.beginPath();
            ctx.arc(sx, sy, sr, 0, Math.PI * 2);
            ctx.fill();
        }
    }
}

function drawButterflyMark(
    ctx: CanvasRenderingContext2D,
    centerX: number,
    centerY: number,
    widthPx: number,
    color: string
) {
    const scale = widthPx / 600;
    const heightPx = 530 * scale;
    ctx.save();
    ctx.translate(centerX - widthPx / 2, centerY - heightPx / 2);
    ctx.scale(scale, scale);
    ctx.fillStyle = color;
    const path = new Path2D(BSKY_BUTTERFLY_PATH);
    ctx.fill(path);
    ctx.restore();
}

function drawAvatarCircle(
    ctx: CanvasRenderingContext2D,
    img: HTMLImageElement | null,
    x: number,
    y: number,
    size: number,
    fallbackText: string,
    fallbackBg: string
) {
    ctx.save();
    ctx.beginPath();
    ctx.arc(x + size / 2, y + size / 2, size / 2, 0, Math.PI * 2);
    ctx.closePath();
    ctx.clip();

    if (img) {
        drawImageCover(ctx, img, x, y, size, size, 0);
    } else {
        ctx.fillStyle = fallbackBg;
        ctx.fillRect(x, y, size, size);
        ctx.fillStyle = '#FFFFFF';
        ctx.font = `700 ${Math.round(size * 0.44)}px ${FONT_FAMILY}`;
        ctx.textAlign = 'center';
        ctx.textBaseline = 'middle';
        ctx.fillText((fallbackText || '?').charAt(0).toUpperCase(), x + size / 2, y + size / 2 + 1);
    }
    ctx.restore();
}

function formatFullTimestamp(iso: string): string {
    try {
        const d = new Date(iso);
        if (Number.isNaN(d.getTime())) return '';
        return d.toLocaleString(undefined, {
            month: 'short',
            day: 'numeric',
            year: 'numeric',
            hour: 'numeric',
            minute: '2-digit',
        });
    } catch {
        return '';
    }
}

function computeMediaHeight(assets: MediaAsset[], maxW: number): number {
    if (assets.length === 0) return 0;
    if (assets.length === 1) {
        const img = assets[0].img;
        const ratio = img.naturalHeight / Math.max(img.naturalWidth, 1);
        return Math.round(Math.min(340, Math.max(190, maxW * ratio)));
    }
    return assets.length === 2 ? 210 : 280;
}

export async function renderPostToCanvas(
    post: Post,
    theme: ShareImageTheme,
    layout: ShareImageLayout = 'card'
): Promise<HTMLCanvasElement> {
    const palette = PALETTES[theme];
    const isStory = layout === 'story';
    const outerPadX = isStory ? STORY_PAD_X : CARD_ONLY_PAD;
    const cardWidth = CANVAS_WIDTH - outerPadX * 2;
    const innerWidth = cardWidth - CARD_PAD * 2;
    const cardRadius = isStory ? 22 : 18;

    // Collect image URLs (up to 4) + video thumbnail fallback
    const mediaSpecs: Array<{ url: string; isVideoThumb: boolean }> = [];
    if (post.images && post.images.length > 0) {
        post.images.slice(0, 4).forEach((img) => {
            if (img.url) mediaSpecs.push({ url: img.url, isVideoThumb: false });
        });
    } else if (post.imageUrls && post.imageUrls.length > 0) {
        post.imageUrls.slice(0, 4).forEach((url) => {
            if (url) mediaSpecs.push({ url, isVideoThumb: false });
        });
    } else if (post.media && post.media.length > 0) {
        post.media.slice(0, 4).forEach((m) => {
            if (m.type === 'video' && m.thumbnailUrl) {
                mediaSpecs.push({ url: m.thumbnailUrl, isVideoThumb: true });
            } else if (m.url && m.type !== 'video') {
                mediaSpecs.push({ url: m.url, isVideoThumb: false });
            }
        });
    } else if (post.video?.thumbnail) {
        mediaSpecs.push({ url: post.video.thumbnail, isVideoThumb: true });
    }

    const avatarUrl = post.author?.avatarUrl || post.author?.avatar;
    const quoteAvatarUrl = post.quotePost?.author?.avatarUrl || post.quotePost?.author?.avatar;

    const [avatarImg, quoteAvatarImg, loadedMedia] = await Promise.all([
        loadCorsSafeImage(avatarUrl),
        post.quotePost ? loadCorsSafeImage(quoteAvatarUrl) : Promise.resolve(null),
        Promise.all(
            mediaSpecs.map(async (spec) => {
                const img = await loadCorsSafeImage(spec.url);
                return img ? { img, isVideoThumb: spec.isVideoThumb } : null;
            })
        ),
    ]);
    const mediaAssets = loadedMedia.filter((m): m is MediaAsset => m !== null);

    // Measure text layout using an offscreen canvas first
    const measureCanvas = document.createElement('canvas');
    const mCtx = measureCanvas.getContext('2d')!;

    const BODY_FONT = `400 19px ${FONT_FAMILY}`;
    const BODY_LINE_H = 27;
    mCtx.font = BODY_FONT;
    const bodyLines = wrapStyledText(mCtx, post.content || '', innerWidth, 14);

    const QUOTE_FONT = `400 14px ${FONT_FAMILY}`;
    const QUOTE_LINE_H = 20;
    mCtx.font = QUOTE_FONT;
    const quoteLines = post.quotePost
        ? wrapStyledText(mCtx, post.quotePost.content || '', innerWidth - 28, 4)
        : [];

    const headerHeight = 52;
    const bodyBlockH = bodyLines.length > 0 ? 16 + bodyLines.length * BODY_LINE_H : 0;
    const mediaH = computeMediaHeight(mediaAssets, innerWidth);
    const mediaBlockH = mediaH > 0 ? 16 + mediaH : 0;
    const quoteBlockH = post.quotePost
        ? 16 + 24 + 22 + (quoteLines.length > 0 ? 6 + quoteLines.length * QUOTE_LINE_H : 0)
        : 0;

    const hasStats =
        (post.repostsCount || 0) > 0 || (post.quotesCount || 0) > 0 || (post.likesCount || 0) > 0;
    const metaBlockH = 16 + 1 + 14 + 18 + (hasStats ? 12 + 18 : 0);

    const cardHeight = CARD_PAD + headerHeight + bodyBlockH + mediaBlockH + quoteBlockH + metaBlockH + CARD_PAD;
    const minStoryTop = 96;
    const minStoryBottom = 96;
    const canvasHeight = isStory
        ? Math.max(STORY_MIN_HEIGHT, cardHeight + minStoryTop + minStoryBottom)
        : cardHeight;

    const canvas = document.createElement('canvas');
    canvas.width = CANVAS_WIDTH * EXPORT_SCALE;
    canvas.height = canvasHeight * EXPORT_SCALE;

    const ctx = canvas.getContext('2d')!;
    ctx.scale(EXPORT_SCALE, EXPORT_SCALE);

    const cardX = outerPadX;
    const cardY = isStory ? Math.round((canvasHeight - cardHeight) / 2) : 0;

    if (isStory) {
        // 1. Vertical sky background (Instagram Story mode)
        drawSkyBackdrop(ctx, CANVAS_WIDTH, canvasHeight, theme);

        // 2. Top Bluesky butterfly mark centered above the card
        const topSpaceMid = Math.max(44, cardY - 46);
        drawButterflyMark(ctx, CANVAS_WIDTH / 2, topSpaceMid, 40, palette.brandColor);

        // 3. Post card container with shadow
        ctx.save();
        ctx.shadowColor = palette.cardShadow;
        ctx.shadowBlur = 36;
        ctx.shadowOffsetY = 14;
        drawRoundedRect(ctx, cardX, cardY, cardWidth, cardHeight, cardRadius);
        ctx.fillStyle = palette.cardBg;
        ctx.fill();
        ctx.restore();

        drawRoundedRect(ctx, cardX, cardY, cardWidth, cardHeight, cardRadius);
        ctx.strokeStyle = palette.cardBorder;
        ctx.lineWidth = 1;
        ctx.stroke();
    } else {
        // Card-only mode (real Bluesky "As image" — crisp standalone card, no sky padding)
        drawRoundedRect(ctx, cardX, cardY, cardWidth, cardHeight, cardRadius);
        ctx.fillStyle = palette.cardBg;
        ctx.fill();
        ctx.strokeStyle = palette.cardBorder;
        ctx.lineWidth = 1;
        ctx.stroke();
    }

    // 4. Author header
    let cursorY = cardY + CARD_PAD;
    const contentX = cardX + CARD_PAD;
    const avatarSize = 48;

    drawAvatarCircle(
        ctx,
        avatarImg,
        contentX,
        cursorY,
        avatarSize,
        post.author?.displayName || post.author?.handle || '?',
        palette.avatarFallbackBg
    );

    const nameX = contentX + avatarSize + 14;
    const logoReserve = isStory ? 0 : 38;
    const nameMaxW = innerWidth - avatarSize - 14 - logoReserve;
    const displayName = post.author?.displayName || post.author?.handle || '';

    ctx.font = `700 17px ${FONT_FAMILY}`;
    ctx.fillStyle = palette.textPrimary;
    ctx.textBaseline = 'top';
    ctx.textAlign = 'left';

    let truncatedName = displayName;
    const badgeSpace = post.author?.isVerified ? 22 : 0;
    while (truncatedName.length > 1 && ctx.measureText(truncatedName).width > nameMaxW - badgeSpace) {
        truncatedName = truncatedName.slice(0, -1);
    }
    if (truncatedName !== displayName) truncatedName = truncatedName.trimEnd() + '…';

    ctx.fillText(truncatedName, nameX, cursorY + 4);

    if (post.author?.isVerified) {
        const bx = nameX + ctx.measureText(truncatedName).width + 10;
        const by = cursorY + 13;
        ctx.save();
        ctx.fillStyle = '#006AFF';
        ctx.beginPath();
        ctx.arc(bx, by, 7.5, 0, Math.PI * 2);
        ctx.fill();
        ctx.strokeStyle = '#FFFFFF';
        ctx.lineWidth = 2;
        ctx.lineCap = 'round';
        ctx.lineJoin = 'round';
        ctx.beginPath();
        ctx.moveTo(bx - 3.2, by + 0.2);
        ctx.lineTo(bx - 0.8, by + 2.6);
        ctx.lineTo(bx + 3.4, by - 2.3);
        ctx.stroke();
        ctx.restore();
    }

    ctx.font = `400 14.5px ${FONT_FAMILY}`;
    ctx.fillStyle = palette.textSecondary;
    ctx.fillText(`@${post.author?.handle || ''}`, nameX, cursorY + 26);

    // Card-only mode places the Bluesky butterfly logo inside the top-right header corner
    if (!isStory) {
        drawButterflyMark(
            ctx,
            cardX + cardWidth - CARD_PAD - 14,
            cursorY + 18,
            26,
            palette.accent
        );
    }

    cursorY += headerHeight;

    // 5. Post body text with accent entities
    if (bodyLines.length > 0) {
        cursorY += 16;
        ctx.font = BODY_FONT;
        ctx.textBaseline = 'top';

        for (const line of bodyLines) {
            let lx = contentX;
            for (const token of line) {
                ctx.fillStyle = token.isAccent ? palette.accent : palette.textPrimary;
                ctx.fillText(token.text, lx, cursorY);
                lx += ctx.measureText(token.text).width;
            }
            cursorY += BODY_LINE_H;
        }
    }

    // 6. Media grid
    if (mediaAssets.length > 0 && mediaH > 0) {
        cursorY += 16;
        const gap = 6;
        const radius = 14;

        ctx.save();
        drawRoundedRect(ctx, contentX, cursorY, innerWidth, mediaH, radius);
        ctx.clip();

        if (mediaAssets.length === 1) {
            drawImageCover(ctx, mediaAssets[0].img, contentX, cursorY, innerWidth, mediaH, 0);
        } else if (mediaAssets.length === 2) {
            const halfW = (innerWidth - gap) / 2;
            drawImageCover(ctx, mediaAssets[0].img, contentX, cursorY, halfW, mediaH, 0);
            drawImageCover(ctx, mediaAssets[1].img, contentX + halfW + gap, cursorY, halfW, mediaH, 0);
        } else if (mediaAssets.length === 3) {
            const halfW = (innerWidth - gap) / 2;
            const halfH = (mediaH - gap) / 2;
            drawImageCover(ctx, mediaAssets[0].img, contentX, cursorY, halfW, mediaH, 0);
            drawImageCover(ctx, mediaAssets[1].img, contentX + halfW + gap, cursorY, halfW, halfH, 0);
            drawImageCover(ctx, mediaAssets[2].img, contentX + halfW + gap, cursorY + halfH + gap, halfW, halfH, 0);
        } else {
            const halfW = (innerWidth - gap) / 2;
            const halfH = (mediaH - gap) / 2;
            drawImageCover(ctx, mediaAssets[0].img, contentX, cursorY, halfW, halfH, 0);
            drawImageCover(ctx, mediaAssets[1].img, contentX + halfW + gap, cursorY, halfW, halfH, 0);
            drawImageCover(ctx, mediaAssets[2].img, contentX, cursorY + halfH + gap, halfW, halfH, 0);
            drawImageCover(ctx, mediaAssets[3].img, contentX + halfW + gap, cursorY + halfH + gap, halfW, halfH, 0);
        }

        // Video play overlay badge if first media is a video thumbnail
        if (mediaAssets.length === 1 && mediaAssets[0].isVideoThumb) {
            const cx = contentX + innerWidth / 2;
            const cy = cursorY + mediaH / 2;
            ctx.fillStyle = 'rgba(0, 0, 0, 0.58)';
            ctx.beginPath();
            ctx.arc(cx, cy, 28, 0, Math.PI * 2);
            ctx.fill();
            ctx.fillStyle = '#FFFFFF';
            ctx.beginPath();
            ctx.moveTo(cx - 8, cy - 13);
            ctx.lineTo(cx - 8, cy + 13);
            ctx.lineTo(cx + 14, cy);
            ctx.closePath();
            ctx.fill();
        }
        ctx.restore();

        drawRoundedRect(ctx, contentX, cursorY, innerWidth, mediaH, radius);
        ctx.strokeStyle = palette.cardBorder;
        ctx.lineWidth = 1;
        ctx.stroke();

        cursorY += mediaH;
    }

    // 7. Quoted post preview card
    if (post.quotePost) {
        cursorY += 16;
        const qH = 24 + 22 + (quoteLines.length > 0 ? 6 + quoteLines.length * QUOTE_LINE_H : 0);
        drawRoundedRect(ctx, contentX, cursorY, innerWidth, qH, 14);
        ctx.fillStyle = palette.quoteBg;
        ctx.fill();
        ctx.strokeStyle = palette.quoteBorder;
        ctx.lineWidth = 1;
        ctx.stroke();

        const qx = contentX + 14;
        let qy = cursorY + 12;
        drawAvatarCircle(
            ctx,
            quoteAvatarImg,
            qx,
            qy,
            20,
            post.quotePost.author?.displayName || post.quotePost.author?.handle || '?',
            palette.avatarFallbackBg
        );

        ctx.font = `600 13.5px ${FONT_FAMILY}`;
        ctx.fillStyle = palette.textPrimary;
        ctx.textBaseline = 'top';
        const qName = post.quotePost.author?.displayName || post.quotePost.author?.handle || '';
        ctx.fillText(qName, qx + 27, qy + 2);
        const qNameW = ctx.measureText(qName).width;

        ctx.font = `400 13px ${FONT_FAMILY}`;
        ctx.fillStyle = palette.textSecondary;
        const qHandle = ` @${post.quotePost.author?.handle || ''}`;
        if (qx + 27 + qNameW + ctx.measureText(qHandle).width < contentX + innerWidth - 14) {
            ctx.fillText(qHandle, qx + 27 + qNameW, qy + 2);
        }

        qy += 28;
        ctx.font = QUOTE_FONT;
        for (const line of quoteLines) {
            let lx = qx;
            for (const token of line) {
                ctx.fillStyle = token.isAccent ? palette.accent : palette.textPrimary;
                ctx.fillText(token.text, lx, qy);
                lx += ctx.measureText(token.text).width;
            }
            qy += QUOTE_LINE_H;
        }

        cursorY += qH;
    }

    // 8. Footer divider, timestamp, and public engagement counts (never includes private viewCount)
    cursorY += 16;
    ctx.strokeStyle = palette.divider;
    ctx.lineWidth = 1;
    ctx.beginPath();
    ctx.moveTo(contentX, cursorY);
    ctx.lineTo(contentX + innerWidth, cursorY);
    ctx.stroke();

    cursorY += 14;
    const timestamp = formatFullTimestamp(post.createdAt);
    ctx.font = `400 13.5px ${FONT_FAMILY}`;
    ctx.fillStyle = palette.textSecondary;
    ctx.textAlign = 'left';
    ctx.fillText(timestamp, contentX, cursorY);

    if (!isStory) {
        ctx.font = `500 13px ${FONT_FAMILY}`;
        ctx.textAlign = 'right';
        ctx.fillText(window.location.host || 'bsky.app', cardX + cardWidth - CARD_PAD, cursorY);
        ctx.textAlign = 'left';
    }
    cursorY += 18;

    if (hasStats) {
        cursorY += 12;
        let sx = contentX;
        const stats: Array<{ count: number; label: string }> = [];
        if ((post.repostsCount || 0) > 0) stats.push({ count: post.repostsCount, label: post.repostsCount === 1 ? 'repost' : 'reposts' });
        if ((post.quotesCount || 0) > 0) stats.push({ count: post.quotesCount, label: post.quotesCount === 1 ? 'quote' : 'quotes' });
        if ((post.likesCount || 0) > 0) stats.push({ count: post.likesCount, label: post.likesCount === 1 ? 'like' : 'likes' });

        for (const item of stats) {
            const numText = item.count.toLocaleString();
            ctx.font = `700 14px ${FONT_FAMILY}`;
            ctx.fillStyle = palette.textPrimary;
            ctx.fillText(numText, sx, cursorY);
            sx += ctx.measureText(numText).width + 4;

            ctx.font = `400 14px ${FONT_FAMILY}`;
            ctx.fillStyle = palette.textSecondary;
            ctx.fillText(item.label, sx, cursorY);
            sx += ctx.measureText(item.label).width + 18;
        }
    }

    // 9. Bottom subtle watermark domain for vertical Story mode
    if (isStory) {
        ctx.font = `600 14px ${FONT_FAMILY}`;
        ctx.fillStyle = palette.footerText;
        ctx.textAlign = 'center';
        ctx.textBaseline = 'middle';
        ctx.fillText(window.location.host || 'bsky.app', CANVAS_WIDTH / 2, cardY + cardHeight + 46);
    }

    return canvas;
}

export function canvasToPngBlob(canvas: HTMLCanvasElement): Promise<Blob> {
    return new Promise((resolve, reject) => {
        canvas.toBlob(
            (blob) => {
                if (blob) resolve(blob);
                else reject(new Error('Failed to export PNG image'));
            },
            'image/png',
            1
        );
    });
}
