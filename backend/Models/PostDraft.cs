using System;

namespace BSkyClone.Models;

public class PostDraft
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string DraftId { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = "{}";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public virtual User User { get; set; } = null!;
}
