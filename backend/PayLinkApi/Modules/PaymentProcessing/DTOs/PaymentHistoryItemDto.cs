namespace PayLinkApi.Modules.PaymentProcessing.DTOs;

/// <summary>One chronologically ordered payment status transition.</summary>
public sealed record PaymentHistoryItemDto(
    string? FromStatus,
    string ToStatus,
    string? Reason,
    Guid? ChangedByUserId,
    DateTimeOffset ChangedAt);
