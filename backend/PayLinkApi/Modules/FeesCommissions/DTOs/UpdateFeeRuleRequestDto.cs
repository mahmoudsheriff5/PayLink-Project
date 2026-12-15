using System.ComponentModel.DataAnnotations;

namespace PayLinkApi.Modules.FeesCommissions.DTOs;

/// <summary>Configuration for a service fee rule.</summary>
public sealed record UpdateFeeRuleRequestDto
{
    [Required]
    [StringLength(20, MinimumLength = 1)]
    public required string FeeType { get; init; }

    public decimal? FixedAmount { get; init; }
    public decimal? PercentageRate { get; init; }
    public decimal? MinFee { get; init; }
    public decimal? TierThreshold { get; init; }
    public decimal? TierLowFee { get; init; }
    public decimal? TierHighFee { get; init; }
}
