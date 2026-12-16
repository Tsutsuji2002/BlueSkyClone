using System;

namespace BSkyClone.Models;

public partial class ProfileLink
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public string Url { get; set; } = null!;

    public string? Title { get; set; }

    public string? IconUrl { get; set; }

    public int SortOrder { get; set; }

    public string? RecordUri { get; set; }

    public string? RecordCid { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual User User { get; set; } = null!;
}
