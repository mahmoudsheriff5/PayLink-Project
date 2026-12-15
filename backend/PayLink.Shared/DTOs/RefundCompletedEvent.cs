namespace PayLink.Shared.DTOs;

/// <summary>Event published after a completed-payment refund is credited to the customer wallet.</summary>
public sealed record RefundCompletedEvent(
    Guid RefundRequestId,
    Guid PaymentId,
    string PaymentReferenceCode,
    Guid CustomerId,
    decimal Amount,
    DateTimeOffset CompletedAt);
