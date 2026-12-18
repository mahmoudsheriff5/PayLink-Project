using Microsoft.Extensions.Logging;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Modules.Notifications.Services;

namespace PayLinkApi.Modules.Notifications.Observers;

// Observer contract for payment and refund lifecycle events (Observer Pattern).
public interface IPaymentEventObserver
{
    Task OnPaymentCompletedAsync(PaymentCompletedEvent paymentEvent, CancellationToken cancellationToken = default);
    Task OnPaymentFailedAsync(PaymentFailedEvent paymentEvent, CancellationToken cancellationToken = default);
    Task OnRefundCompletedAsync(RefundCompletedEvent refundEvent, CancellationToken cancellationToken = default);
}

// Concrete observer that dispatches customer SMS & Push notifications when payment/refund events fire.
public sealed class NotificationPaymentEventObserver : IPaymentEventObserver
{
    private readonly INotificationService _notificationService;

    public NotificationPaymentEventObserver(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    public Task OnPaymentCompletedAsync(PaymentCompletedEvent paymentEvent, CancellationToken cancellationToken = default) =>
        _notificationService.SendPaymentCompletedAsync(paymentEvent, cancellationToken);

    public Task OnPaymentFailedAsync(PaymentFailedEvent paymentEvent, CancellationToken cancellationToken = default) =>
        _notificationService.SendPaymentFailedAsync(paymentEvent, cancellationToken);

    public Task OnRefundCompletedAsync(RefundCompletedEvent refundEvent, CancellationToken cancellationToken = default) =>
        _notificationService.SendRefundCompletedAsync(refundEvent, cancellationToken);
}

// In-process Subject (Observer Pattern) that isolates observer failures so payments never roll back.
public sealed class InProcessPaymentEventPublisher : IPaymentEventPublisher
{
    private readonly IEnumerable<IPaymentEventObserver> _observers;
    private readonly ILogger<InProcessPaymentEventPublisher> _logger;

    public InProcessPaymentEventPublisher(
        IEnumerable<IPaymentEventObserver> observers,
        ILogger<InProcessPaymentEventPublisher> logger)
    {
        _observers = observers;
        _logger = logger;
    }

    public async Task PublishPaymentCompletedAsync(
        PaymentCompletedEvent paymentEvent,
        CancellationToken cancellationToken = default)
    {
        foreach (var observer in _observers)
        {
            try
            {
                await observer.OnPaymentCompletedAsync(paymentEvent, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Observer {Observer} failed handling PaymentCompletedEvent for payment {PaymentId}.",
                    observer.GetType().Name,
                    paymentEvent.PaymentId);
            }
        }
    }

    public async Task PublishPaymentFailedAsync(
        PaymentFailedEvent paymentEvent,
        CancellationToken cancellationToken = default)
    {
        foreach (var observer in _observers)
        {
            try
            {
                await observer.OnPaymentFailedAsync(paymentEvent, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Observer {Observer} failed handling PaymentFailedEvent for payment {PaymentId}.",
                    observer.GetType().Name,
                    paymentEvent.PaymentId);
            }
        }
    }

    public async Task PublishRefundCompletedAsync(
        RefundCompletedEvent refundEvent,
        CancellationToken cancellationToken = default)
    {
        foreach (var observer in _observers)
        {
            try
            {
                await observer.OnRefundCompletedAsync(refundEvent, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Observer {Observer} failed handling RefundCompletedEvent for refund {RefundRequestId}.",
                    observer.GetType().Name,
                    refundEvent.RefundRequestId);
            }
        }
    }
}
