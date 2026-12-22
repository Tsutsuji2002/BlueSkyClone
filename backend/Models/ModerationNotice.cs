using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BSkyClone.Models;

public class ModerationNotice
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid UserId { get; set; }

    [ForeignKey("UserId")]
    public virtual User User { get; set; } = null!;

    [Required]
    [MaxLength(32)]
    public string ActionType { get; set; } = "info"; // warning, strike, label, takedown, suspension, info

    [Required]
    [MaxLength(200)]
    public string Title { get; set; } = string.Empty;

    [Required]
    public string Message { get; set; } = string.Empty;

    [MaxLength(32)]
    public string? SubjectType { get; set; } // account, post

    [MaxLength(512)]
    public string? SubjectUri { get; set; }

    [MaxLength(100)]
    public string? LabelVal { get; set; }

    public int StrikePoints { get; set; } = 0;

    public DateTime? ExpiresAt { get; set; }

    public bool IsResolved { get; set; } = false;

    public bool IsRead { get; set; } = false;

    public Guid? CreatedByAdminId { get; set; }

    public Guid? RelatedReportId { get; set; }

    [MaxLength(256)]
    public string? ExternalId { get; set; } // Optional remote Ozone/Bluesky notification or action ID

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public virtual ICollection<ModerationAppeal> Appeals { get; set; } = new List<ModerationAppeal>();
}

