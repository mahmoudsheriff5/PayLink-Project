namespace PayLinkApi.Modules.FeesCommissions.DTOs;

/// <summary>Returns the active fee configuration for a service.</summary>
public sealed record FeeRuleResponseDto(
    Guid Id,
    Guid ServiceId,
    string FeeType,
    decimal? FixedAmount,
    decimal? PercentageRate,
    decimal? MinFee,
    decimal? TierThreshold,
    decimal? TierLowFee,
    decimal? TierHighFee,
    bool IsActive,
    DateTimeOffset UpdatedAt);
