namespace PayLinkApi.Modules.FeesCommissions.DTOs;

/// <summary>Returns the created biller-level promotion.</summary>
public sealed record PromotionResponseDto(
    Guid Id,
    Guid BillerId,
    string Name,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    bool IsActive);
