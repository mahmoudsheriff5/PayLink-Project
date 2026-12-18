using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.Notifications.DTOs;
using PayLinkApi.Modules.Notifications.Entities;
using PayLinkApi.Modules.Notifications.Options;
using PayLinkApi.Modules.Notifications.Providers;

namespace PayLinkApi.Modules.Notifications.Services;

public interface INotificationService
{
    Task<IReadOnlyList<NotificationDto>> SendPaymentCompletedAsync(
        PaymentCompletedEvent paymentEvent,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<NotificationDto>> SendPaymentFailedAsync(
        PaymentFailedEvent paymentEvent,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<NotificationDto>> SendRefundCompletedAsync(
        RefundCompletedEvent refundEvent,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<NotificationDto>> GetUserNotificationsAsync(
        Guid userId,
        CancellationToken cancellationToken = default);
}

// Dispatches templated SMS/Push notifications and retries failed deliveries up to 3 times before marking UNDELIVERED.
public sealed class NotificationService : INotificationService
{
    private static readonly string[] DefaultChannels = ["SMS", "PUSH"];

    private readonly PayLinkDbContext _db;
    private readonly IReadOnlyDictionary<string, INotificationChannelProvider> _providers;
    private readonly IAuditLogService _auditLogService;
    private readonly IOptionsMonitor<NotificationOptions> _options;
    private readonly ILogger<NotificationService> _logger;

    public NotificationService(
        PayLinkDbContext db,
        IEnumerable<INotificationChannelProvider> providers,
        IAuditLogService auditLogService,
        IOptionsMonitor<NotificationOptions> options,
        ILogger<NotificationService> logger)
    {
        _db = db;
        _providers = providers.ToDictionary(
            p => p.Channel.ToUpperInvariant(),
            StringComparer.OrdinalIgnoreCase);
        _auditLogService = auditLogService;
        _options = options;
        _logger = logger;
    }

    public Task<IReadOnlyList<NotificationDto>> SendPaymentCompletedAsync(
        PaymentCompletedEvent paymentEvent,
        CancellationToken cancellationToken = default)
    {
        var message =
            $"PayLink: Payment {paymentEvent.ReferenceCode} for {paymentEvent.TotalAmount:0.00} EGP " +
            $"(bill {paymentEvent.BillAmount:0.00} + fee {paymentEvent.FeeAmount:0.00}) completed successfully.";

        return DispatchChannelsAsync(
            paymentEvent.CustomerId,
            paymentEvent.PaymentId,
            refundRequestId: null,
            message,
            DefaultChannels,
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationDto>> SendPaymentFailedAsync(
        PaymentFailedEvent paymentEvent,
        CancellationToken cancellationToken = default)
    {
        var message =
            $"PayLink: Payment {paymentEvent.ReferenceCode} for {paymentEvent.TotalAmount:0.00} EGP failed " +
            $"({paymentEvent.FailureReason}). Held funds have been released to your wallet.";

        return DispatchChannelsAsync(
            paymentEvent.CustomerId,
            paymentEvent.PaymentId,
            refundRequestId: null,
            message,
            DefaultChannels,
            cancellationToken);
    }

    public Task<IReadOnlyList<NotificationDto>> SendRefundCompletedAsync(
        RefundCompletedEvent refundEvent,
        CancellationToken cancellationToken = default)
    {
        var message =
            $"PayLink: Your refund of {refundEvent.Amount:0.00} EGP for payment " +
            $"{refundEvent.PaymentReferenceCode} has been credited to your wallet.";

        return DispatchChannelsAsync(
            refundEvent.CustomerId,
            refundEvent.PaymentId,
            refundEvent.RefundRequestId,
            message,
            DefaultChannels,
            cancellationToken);
    }

    public async Task<IReadOnlyList<NotificationDto>> GetUserNotificationsAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        return await _db.Notifications
            .AsNoTracking()
            .Where(n => n.RecipientUserId == userId)
            .OrderByDescending(n => n.CreatedAt)
            .Select(n => MapToDto(n))
            .ToListAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<NotificationDto>> DispatchChannelsAsync(
        Guid recipientUserId,
        Guid? paymentId,
        Guid? refundRequestId,
        string message,
        IEnumerable<string> channels,
        CancellationToken cancellationToken)
    {
        var recipient = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == recipientUserId, cancellationToken);

        var results = new List<NotificationDto>();

        foreach (var rawChannel in channels)
        {
            var channel = rawChannel.ToUpperInvariant();

            // Deduplicate: avoid sending the exact same notification twice for the same payment/refund + channel.
            var existing = await FindExistingAsync(recipientUserId, paymentId, refundRequestId, channel, message, cancellationToken);
            if (existing is not null)
            {
                results.Add(MapToDto(existing));
                continue;
            }

            var now = DateTime.UtcNow;
            var notification = new Notification
            {
                Id = Guid.NewGuid(),
                PaymentId = paymentId,
                RecipientUserId = recipientUserId,
                Channel = channel,
                Status = "PENDING",
                Message = message,
                AttemptCount = 0,
                CreatedAt = now,
                UpdatedAt = now
            };

            _db.Notifications.Add(notification);

            if (refundRequestId.HasValue)
            {
                _db.RefundNotifications.Add(new RefundNotification
                {
                    RefundRequestId = refundRequestId.Value,
                    NotificationId = notification.Id
                });
            }

            await _db.SaveChangesAsync(cancellationToken);

            var recipientAddress = channel switch
            {
                "SMS" => recipient?.Phone ?? recipientUserId.ToString(),
                "EMAIL" => recipient?.Email ?? recipientUserId.ToString(),
                _ => recipientUserId.ToString()
            };

            await DeliverWithRetryAsync(notification, recipientAddress, cancellationToken);
            results.Add(MapToDto(notification));
        }

        return results;
    }

    private async Task<Notification?> FindExistingAsync(
        Guid recipientUserId,
        Guid? paymentId,
        Guid? refundRequestId,
        string channel,
        string message,
        CancellationToken cancellationToken)
    {
        if (refundRequestId.HasValue)
        {
            return await _db.RefundNotifications
                .Where(rn => rn.RefundRequestId == refundRequestId.Value)
                .Select(rn => rn.Notification)
                .FirstOrDefaultAsync(n => n.Channel == channel, cancellationToken);
        }

        if (paymentId.HasValue)
        {
            return await _db.Notifications
                .FirstOrDefaultAsync(
                    n => n.PaymentId == paymentId.Value
                        && n.RecipientUserId == recipientUserId
                        && n.Channel == channel
                        && n.Message == message,
                    cancellationToken);
        }

        return null;
    }

    private async Task DeliverWithRetryAsync(
        Notification notification,
        string recipientAddress,
        CancellationToken cancellationToken)
    {
        // Guard against duplicate execution if already delivered (US-23 Scenario 2).
        if (notification.Status == "SENT")
        {
            return;
        }

        var maxRetries = Math.Max(0, _options.CurrentValue.MaxRetries);
        var maxAttempts = 1 + maxRetries; // Initial delivery + 3 retries = 4 total attempts.
        var retryDelayMs = Math.Max(0, _options.CurrentValue.RetryDelayMs);

        if (!_providers.TryGetValue(notification.Channel, out var provider))
        {
            notification.AttemptCount = 1;
            notification.Status = "UNDELIVERED";
            notification.LastError = $"No notification provider registered for channel '{notification.Channel}'.";
            notification.NextRetryAt = null;
            notification.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);
            return;
        }

        string? lastError = null;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            notification.AttemptCount = attempt;
            notification.UpdatedAt = DateTime.UtcNow;

            NotificationDeliveryResult result;
            try
            {
                result = await provider.SendAsync(
                    notification.RecipientUserId,
                    recipientAddress,
                    notification.Message,
                    cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Notification {NotificationId} ({Channel}) attempt {Attempt}/{MaxAttempts} threw exception.",
                    notification.Id,
                    notification.Channel,
                    attempt,
                    maxAttempts);
                result = new NotificationDeliveryResult(false, ex.Message);
            }

            if (result.IsSuccess)
            {
                notification.Status = "SENT";
                notification.LastError = null;
                notification.NextRetryAt = null;
                notification.UpdatedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(cancellationToken);
                return;
            }

            lastError = string.IsNullOrWhiteSpace(result.ErrorMessage)
                ? "Notification provider returned failure."
                : result.ErrorMessage;

            notification.LastError = lastError;

            if (attempt < maxAttempts)
            {
                notification.Status = "PENDING";
                notification.NextRetryAt = DateTime.UtcNow.AddMilliseconds(retryDelayMs);
                await _db.SaveChangesAsync(cancellationToken);

                if (retryDelayMs > 0)
                {
                    await Task.Delay(retryDelayMs, cancellationToken);
                }
            }
        }

        notification.Status = "UNDELIVERED";
        notification.LastError = lastError;
        notification.NextRetryAt = null;
        notification.UpdatedAt = DateTime.UtcNow;

        await _auditLogService.LogAsync(
            actorUserId: null,
            actorType: "SYSTEM",
            action: "NOTIFICATION_UNDELIVERED",
            entityType: "Notification",
            entityId: notification.Id,
            reason: lastError ?? "Exhausted notification retry attempts.",
            metadata: JsonSerializer.Serialize(new
            {
                notification.PaymentId,
                notification.RecipientUserId,
                notification.Channel,
                notification.AttemptCount
            }));

        await _db.SaveChangesAsync(cancellationToken);
    }

    private static NotificationDto MapToDto(Notification n) => new(
        n.Id,
        n.PaymentId,
        n.RecipientUserId,
        n.Channel,
        n.Status,
        n.Message,
        n.AttemptCount,
        n.NextRetryAt,
        n.LastError,
        n.CreatedAt,
        n.UpdatedAt);
}
