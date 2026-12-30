using BSkyClone.Models;
using HtmlAgilityPack;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace BSkyClone.Services;

public class LinkService : ILinkService
{
    private readonly HttpClient _httpClient;
    private readonly ICacheService _cacheService;

    public LinkService(HttpClient httpClient, ICacheService cacheService)
    {
        _httpClient = httpClient;
        _cacheService = cacheService;
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "BSkyClone-LinkPreview-Bot/1.0");
    }

    public async Task<LinkPreview?> GetLinkPreviewAsync(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;

        var urlMatch = Regex.Match(content, @"(https?://[^\s]+)");
        if (!urlMatch.Success) return null;

        string url = urlMatch.Value;

        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
            request.Headers.Add("Accept-Language", "en-US,en;q=0.9");

            var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode) return null;

            var html = await response.Content.ReadAsStringAsync();
            var doc = new HtmlDocument();
            doc.LoadHtml(html);

            var preview = new LinkPreview
            {
                Id = Guid.NewGuid(),
                Url = url,
                CreatedAt = DateTime.UtcNow,
                Domain = new Uri(url).Host.ToLower().Replace("www.", "")
            };

            // Try OpenGraph tags first
            preview.Title = GetMetaTag(doc, "og:title") ?? GetMetaTag(doc, "twitter:title") ?? doc.DocumentNode.SelectSingleNode("//title")?.InnerText;
            preview.Description = GetMetaTag(doc, "og:description") ?? GetMetaTag(doc, "twitter:description") ?? GetMetaTag(doc, "description");
            preview.Image = GetMetaTag(doc, "og:image") ?? GetMetaTag(doc, "twitter:image");

            // Specialized handling for YouTube to ensure we get the thumbnail even if OG fails
            if (preview.Domain.Contains("youtube.com") || preview.Domain.Contains("youtu.be"))
            {
                if (string.IsNullOrEmpty(preview.Image))
                {
                    var videoIdMatch = Regex.Match(url, @"(?:v=|\/v\/|embed\/|youtu\.be\/|\/shorts\/)([^""&?\/\s]{11})");
                    if (videoIdMatch.Success)
                    {
                        var videoId = videoIdMatch.Groups[1].Value;
                        preview.Image = $"https://img.youtube.com/vi/{videoId}/maxresdefault.jpg";
                    }
                }
                
                if (preview.Title != null && (preview.Title.Contains("YouTube") && preview.Title.Length < 10))
                {
                    // If title is just "YouTube", try to find a better one from the doc
                    var h1 = doc.DocumentNode.SelectSingleNode("//h1")?.InnerText;
                    if (!string.IsNullOrEmpty(h1)) preview.Title = h1;
                }
            }

            // Clean up title
            if (preview.Title != null)
            {
                preview.Title = HtmlEntity.DeEntitize(preview.Title).Trim();
            }

            // Clean up description
            if (preview.Description != null)
            {
                preview.Description = HtmlEntity.DeEntitize(preview.Description).Trim();
            }

            return preview;
        }
        catch (Exception ex)
        {
            // Log error
            Console.WriteLine($"Error fetching link preview for {url}: {ex.Message}");
            return null;
        }
    }

    public async Task<BandcampEmbedDto?> ResolveBandcampEmbedAsync(string url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;

        // SSRF guard: only allow *.bandcamp.com (track or album pages)
        var host = uri.Host.ToLowerInvariant();
        if (!host.EndsWith(".bandcamp.com") && host != "bandcamp.com")
        {
            return null;
        }

        var path = uri.AbsolutePath.ToLowerInvariant();
        if (!path.Contains("/track/") && !path.Contains("/album/"))
        {
            return null;
        }

        var urlHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri)));
        var cacheKey = $"bandcamp_embed_v1:{urlHash}";
        var missKey = $"bandcamp_embed_miss_v1:{urlHash}";

        var cached = await _cacheService.GetAsync<BandcampEmbedDto>(cacheKey);
        if (cached != null) return cached;

        var cachedMiss = await _cacheService.GetAsync<string>(missKey);
        if (cachedMiss == "1") return null;

        try
        {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, ct);

            var request = new HttpRequestMessage(HttpMethod.Get, uri.AbsoluteUri);
            request.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
            request.Headers.Add("Accept-Language", "en-US,en;q=0.9");

            var response = await _httpClient.SendAsync(request, linkedCts.Token);
            if (!response.IsSuccessStatusCode)
            {
                await _cacheService.SetAsync(missKey, "1", TimeSpan.FromHours(1));
                return null;
            }

            var html = await response.Content.ReadAsStringAsync(linkedCts.Token);
            var doc = new HtmlDocument();
            doc.LoadHtml(html);

            var (embedType, embedId) = ExtractBandcampEmbedTarget(doc, html);
            if (embedType == null || embedId == null)
            {
                await _cacheService.SetAsync(missKey, "1", TimeSpan.FromHours(1));
                return null;
            }

            var embedUrl = $"https://bandcamp.com/EmbeddedPlayer/{embedType}={embedId}/size=large/bgcol=ffffff/linkcol=006aff/tracklist=false/artwork=small/transparent=true/";
            var title = GetMetaTag(doc, "og:title") ?? GetMetaTag(doc, "twitter:title");
            var description = GetMetaTag(doc, "og:description") ?? GetMetaTag(doc, "twitter:description");
            var image = GetMetaTag(doc, "og:image") ?? GetMetaTag(doc, "twitter:image");

            if (title != null) title = HtmlEntity.DeEntitize(title).Trim();
            if (description != null) description = HtmlEntity.DeEntitize(description).Trim();

            var result = new BandcampEmbedDto(embedUrl, embedType, embedId, title, description, image);
            await _cacheService.SetAsync(cacheKey, result, TimeSpan.FromHours(24));
            return result;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error resolving Bandcamp embed for {uri.AbsoluteUri}: {ex.Message}");
            return null;
        }
    }

    private (string? Type, string? Id) ExtractBandcampEmbedTarget(HtmlDocument doc, string html)
    {
        // Prefer twitter:player / og:video pointing directly at bandcamp.com/EmbeddedPlayer/
        var playerCandidates = new[]
        {
            GetMetaTag(doc, "twitter:player"),
            GetMetaTag(doc, "og:video"),
            GetMetaTag(doc, "og:video:url"),
            GetMetaTag(doc, "og:video:secure_url")
        };

        foreach (var candidate in playerCandidates)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            if (!Uri.TryCreate(candidate, UriKind.Absolute, out var playerUri)) continue;
            if (!playerUri.Host.Equals("bandcamp.com", StringComparison.OrdinalIgnoreCase)) continue;

            var match = Regex.Match(playerUri.AbsolutePath, @"/(track|album)=([0-9]+)", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                return (match.Groups[1].Value.ToLowerInvariant(), match.Groups[2].Value);
            }
        }

        // Fallback: bc-page-properties meta tag (contains {"item_type":"t"|"a","item_id":12345})
        var pagePropsRaw = GetMetaTag(doc, "bc-page-properties");
        if (!string.IsNullOrWhiteSpace(pagePropsRaw))
        {
            var decoded = HtmlEntity.DeEntitize(pagePropsRaw);
            var typeMatch = Regex.Match(decoded, @"""item_type""\s*:\s*""([ta])""", RegexOptions.IgnoreCase);
            var idMatch = Regex.Match(decoded, @"""item_id""\s*:\s*([0-9]+)");
            if (typeMatch.Success && idMatch.Success)
            {
                var mappedType = typeMatch.Groups[1].Value.Equals("t", StringComparison.OrdinalIgnoreCase) ? "track" : "album";
                return (mappedType, idMatch.Groups[1].Value);
            }
        }

        // Fallback: raw EmbeddedPlayer reference in HTML
        var rawMatch = Regex.Match(html, @"https://bandcamp\.com/EmbeddedPlayer/(track|album)=([0-9]+)", RegexOptions.IgnoreCase);
        if (rawMatch.Success)
        {
            return (rawMatch.Groups[1].Value.ToLowerInvariant(), rawMatch.Groups[2].Value);
        }

        return (null, null);
    }

    private string? GetMetaTag(HtmlDocument doc, string property)
    {
        var node = doc.DocumentNode.SelectSingleNode($"//meta[@property='{property}']") 
                ?? doc.DocumentNode.SelectSingleNode($"//meta[@name='{property}']");
        
        return node?.Attributes["content"]?.Value;
    }
}
