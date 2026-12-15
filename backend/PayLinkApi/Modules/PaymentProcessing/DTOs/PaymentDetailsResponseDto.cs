namespace PayLinkApi.Modules.PaymentProcessing.DTOs;

/// <summary>Payment details and the complete status transition history.</summary>
public sealed record PaymentDetailsResponseDto(
    PaymentResponseDto Payment,
    IReadOnlyList<PaymentHistoryItemDto> StatusHistory);
