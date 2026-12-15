namespace PayLink.Shared.DTOs;

//Event published after a failed payment's held funds have been released.
public sealed record PaymentFailedEvent(
    Guid PaymentId,
    string ReferenceCode,
    Guid CustomerId,
    Guid? AgentId,
    Guid ServiceId,
    decimal TotalAmount,
    string FailureReason,
    DateTimeOffset FailedAt);
