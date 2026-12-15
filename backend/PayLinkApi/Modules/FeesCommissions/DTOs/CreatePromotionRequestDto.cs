using System.ComponentModel.DataAnnotations;

namespace PayLinkApi.Modules.FeesCommissions.DTOs;

/// <summary>Request data for creating a biller-level fee-waiver promotion.</summary>
public sealed record CreatePromotionRequestDto
{
    [Required]
    public required Guid BillerId { get; init; }

    [Required]
    [StringLength(150, MinimumLength = 1)]
    public required string Name { get; init; }

    [Required]
    public required DateTimeOffset StartsAt { get; init; }

    [Required]
    public required DateTimeOffset EndsAt { get; init; }

    public bool IsActive { get; init; } = true;
}
