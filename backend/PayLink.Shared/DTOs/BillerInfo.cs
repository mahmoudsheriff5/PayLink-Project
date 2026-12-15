namespace PayLink.Shared.DTOs;

/// <summary>Identifies a biller and its availability in the biller catalog.</summary>
public sealed record BillerInfo(
    Guid BillerId,
    string BillerCode,
    string Name,
    bool IsActive);
