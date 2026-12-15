namespace PayLinkApi.Modules.PaymentProcessing.DTOs;

/// <summary>Returns the current state and monetary breakdown of a payment.</summary>
public sealed record PaymentResponseDto(
    Guid PaymentId,
    string ReferenceCode,
    string Status,
    decimal BillAmount,
    decimal FeeAmount,
    decimal TotalAmount,
    decimal CommissionAmount,
    string? FailureReason,
    string? BillerReference,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
