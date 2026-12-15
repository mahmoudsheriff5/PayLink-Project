using PayLink.Shared.DTOs;

namespace PayLink.Shared.Interfaces;

//Publishes payment lifecycle events to downstream consumers.
public interface IPaymentEventPublisher
{
    //Publishes the completed-payment event; implementations should deduplicate by PaymentId.
    Task PublishPaymentCompletedAsync(
        PaymentCompletedEvent paymentEvent,
        CancellationToken cancellationToken = default);

    //Publishes the failed-payment event; implementations should deduplicate by PaymentId.
    Task PublishPaymentFailedAsync(
        PaymentFailedEvent paymentEvent,
        CancellationToken cancellationToken = default);

    /// <summary>Publishes the event for a completed refund request.</summary>
    Task PublishRefundCompletedAsync(
        RefundCompletedEvent refundEvent,
        CancellationToken cancellationToken = default);
}
