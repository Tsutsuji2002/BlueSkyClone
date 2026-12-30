using System;

namespace BSkyClone.Models;

public class PostVersion
{
    public Guid Id { get; set; }
    public Guid PostId { get; set; }
    public int VersionNumber { get; set; }
    public string? Content { get; set; }
    public string? FacetsJson { get; set; }
    public string? AltTextsJson { get; set; }
    public string? Cid { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public virtual Post Post { get; set; } = null!;
}
