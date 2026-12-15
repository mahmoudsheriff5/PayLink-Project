namespace PayLinkApi.Modules.PaymentProcessing.DTOs;

/// <summary>Refund request details and its current review state.</summary>
public sealed record RefundRequestResponseDto(
    Guid RefundRequestId,
    Guid PaymentId,
    string PaymentReferenceCode,
    decimal Amount,
    string Status,
    string Reason,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReviewedAt);
