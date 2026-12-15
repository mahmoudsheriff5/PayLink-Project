namespace PayLinkApi.Modules.PaymentProcessing.DTOs;

/// <summary>Returns the verified bill amount and calculated PayLink charges.</summary>
public sealed record BillInquiryResponseDto(
    decimal BillAmount,
    decimal FeeAmount,
    decimal TotalAmount,
    bool PromoApplied,
    string? BillerReference);
