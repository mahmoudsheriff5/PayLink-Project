namespace PayLink.Shared.DTOs;

//Event published after a payment is completed and its financial settlement succeeds.
public sealed record PaymentCompletedEvent(
    Guid PaymentId,
    string ReferenceCode,
    Guid CustomerId,
    Guid? AgentId,
    Guid ServiceId,
    decimal BillAmount,
    decimal FeeAmount,
    decimal TotalAmount,
    decimal CommissionAmount,
    string? BillerReference,
    DateTimeOffset CompletedAt);
