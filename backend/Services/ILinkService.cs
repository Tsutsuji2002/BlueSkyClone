using BSkyClone.Models;

namespace BSkyClone.Services;

public record BandcampEmbedDto(
    string EmbedUrl,
    string Type,
    string Id,
    string? Title = null,
    string? Description = null,
    string? Image = null
);

public interface ILinkService
{
    Task<LinkPreview?> GetLinkPreviewAsync(string content);
    Task<BandcampEmbedDto?> ResolveBandcampEmbedAsync(string url, CancellationToken ct = default);
}
