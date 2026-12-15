namespace PayLink.Shared.DTOs;

/// <summary>Identifies a service and its owning biller as represented in the biller catalog.</summary>
public sealed record BillerServiceInfo(
    Guid BillerId,
    string BillerCode,
    string BillerName,
    Guid ServiceId,
    string ServiceName,
    bool IsActive);
