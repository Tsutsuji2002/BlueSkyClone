using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BSkyClone.Models;

public class ModerationAppeal
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid NoticeId { get; set; }

    [ForeignKey("NoticeId")]
    public virtual ModerationNotice Notice { get; set; } = null!;

    public Guid UserId { get; set; }

    [ForeignKey("UserId")]
    public virtual User User { get; set; } = null!;

    [Required]
    [MaxLength(1000)]
    public string Reason { get; set; } = string.Empty;

    [Required]
    [MaxLength(20)]
    public string Status { get; set; } = "pending"; // pending, approved, rejected

    [MaxLength(1000)]
    public string? ResolutionNote { get; set; }

    public Guid? ReviewedByAdminId { get; set; }

    public DateTime? ReviewedAt { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

