using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace BSkyClone.DTOs;

public record DraftPostDto(
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("langs")] List<string>? Langs = null,
    [property: JsonPropertyName("labels")] List<string>? Labels = null,
    [property: JsonPropertyName("replyRestriction")] string? ReplyRestriction = null,
    [property: JsonPropertyName("allowQuotes")] bool? AllowQuotes = null,
    [property: JsonPropertyName("externalUrl")] string? ExternalUrl = null,
    [property: JsonPropertyName("externalTitle")] string? ExternalTitle = null,
    [property: JsonPropertyName("externalDescription")] string? ExternalDescription = null,
    [property: JsonPropertyName("quoteUri")] string? QuoteUri = null,
    [property: JsonPropertyName("quoteCid")] string? QuoteCid = null
);

public record DraftDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("createdAt")] string CreatedAt,
    [property: JsonPropertyName("updatedAt")] string UpdatedAt,
    [property: JsonPropertyName("deviceId")] string? DeviceId,
    [property: JsonPropertyName("deviceName")] string? DeviceName,
    [property: JsonPropertyName("posts")] List<DraftPostDto> Posts
);

public record DraftListResponseDto(
    [property: JsonPropertyName("drafts")] List<DraftDto> Drafts,
    [property: JsonPropertyName("cursor")] string? Cursor = null
);

public class SaveDraftRequest
{
    public string Text { get; set; } = string.Empty;
    public List<string>? Langs { get; set; }
    public List<string>? Labels { get; set; }
    public string? ReplyRestriction { get; set; }
    public bool AllowQuotes { get; set; } = true;
    public string? ExternalUrl { get; set; }
    public string? ExternalTitle { get; set; }
    public string? ExternalDescription { get; set; }
    public string? QuoteUri { get; set; }
    public string? QuoteCid { get; set; }
    public string? DeviceId { get; set; }
    public string? DeviceName { get; set; }
}
