using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PayLink.Shared.DTOs;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.BillerCatalog.Entities;
using PayLinkApi.Modules.Notifications.DTOs;
using PayLinkApi.Modules.Notifications.Observers;
using PayLinkApi.Modules.Notifications.Options;
using PayLinkApi.Modules.Notifications.Providers;
using PayLinkApi.Modules.Notifications.Services;
using PayLinkApi.Modules.PaymentProcessing.Entities;
using Xunit;

namespace PayLinkApi.Tests.Modules.Notifications;

public sealed class NotificationServiceTests
{
    // Hard Case #5: SMS provider is down when a payment completes ->
    // payment stays Completed, SMS is retried 3 times (4 total attempts) then marked UNDELIVERED.
    [Fact]
    public async Task HardCase5_SmsProviderDown_RetriesThreeTimesMarksUndelivered_AndDoesNotAffectCompletedPayment()
    {
        var options = CreateMySqlOptions();
        var (customerId, paymentId, referenceCode) = await SeedCompletedPaymentAsync(options);

        var smsProvider = new ScriptedChannelProvider("SMS", failCount: 10); // Always fails
        var pushProvider = new ScriptedChannelProvider("PUSH", failCount: 0); // Succeeds immediately

        await using (var db = new PayLinkDbContext(options))
        {
            var notificationService = new NotificationService(
                db,
                new INotificationChannelProvider[] { smsProvider, pushProvider },
                new AuditLogService(db),
                new StaticOptionsMonitor<NotificationOptions>(new NotificationOptions { MaxRetries = 3, RetryDelayMs = 0 }),
                NullLogger<NotificationService>.Instance);

            var observer = new NotificationPaymentEventObserver(notificationService);
            var publisher = new InProcessPaymentEventPublisher(
                new IPaymentEventObserver[] { observer },
                NullLogger<InProcessPaymentEventPublisher>.Instance);

            var evt = new PaymentCompletedEvent(
                paymentId,
                referenceCode,
                customerId,
                AgentId: null,
                ServiceId: Guid.NewGuid(),
                BillAmount: 350.00m,
                FeeAmount: 2.50m,
                TotalAmount: 352.50m,
                CommissionAmount: 0m,
                BillerReference: "ELC-12345",
                CompletedAt: DateTimeOffset.UtcNow);

            await publisher.PublishPaymentCompletedAsync(evt);
        }

        await using var verifyDb = new PayLinkDbContext(options);
        var payment = await verifyDb.Payments.AsNoTracking().SingleAsync(p => p.Id == paymentId);
        Assert.Equal("COMPLETED", payment.Status);

        var notifications = await verifyDb.Notifications
            .AsNoTracking()
            .Where(n => n.PaymentId == paymentId)
            .ToListAsync();

        var sms = Assert.Single(notifications, n => n.Channel == "SMS");
        Assert.Equal("UNDELIVERED", sms.Status);
        Assert.Equal(4, sms.AttemptCount); // 1 initial + 3 retries
        Assert.Equal(4, smsProvider.Calls);
        Assert.False(string.IsNullOrWhiteSpace(sms.LastError));

        var push = Assert.Single(notifications, n => n.Channel == "PUSH");
        Assert.Equal("SENT", push.Status);
        Assert.Equal(1, push.AttemptCount);

        var audit = await verifyDb.AuditLogs
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Action == "NOTIFICATION_UNDELIVERED" && a.EntityId == sms.Id);
        Assert.NotNull(audit);
    }

    // US-23: Notification recovers on a retry attempt and stops retrying.
    [Fact]
    public async Task SendPaymentCompletedAsync_WhenSmsSucceedsOnSecondRetry_MarksSentAndStopsRetrying()
    {
        var options = CreateMySqlOptions();
        var (customerId, paymentId, referenceCode) = await SeedCompletedPaymentAsync(options);

        var smsProvider = new ScriptedChannelProvider("SMS", failCount: 2); // Fails twice, succeeds on 3rd attempt
        var pushProvider = new ScriptedChannelProvider("PUSH", failCount: 0);

        await using var db = new PayLinkDbContext(options);
        var service = new NotificationService(
            db,
            new INotificationChannelProvider[] { smsProvider, pushProvider },
            new AuditLogService(db),
            new StaticOptionsMonitor<NotificationOptions>(new NotificationOptions { MaxRetries = 3, RetryDelayMs = 0 }),
            NullLogger<NotificationService>.Instance);

        var results = await service.SendPaymentCompletedAsync(new PaymentCompletedEvent(
            paymentId,
            referenceCode,
            customerId,
            null,
            Guid.NewGuid(),
            100m,
            2.50m,
            102.50m,
            0m,
            "ELC-999",
            DateTimeOffset.UtcNow));

        var sms = Assert.Single(results, n => n.Channel == "SMS");
        Assert.Equal("SENT", sms.Status);
        Assert.Equal(3, sms.AttemptCount);
        Assert.Equal(3, smsProvider.Calls);
        Assert.Null(sms.LastError);
    }

    // US-22: Failed payment dispatches SMS & PUSH notifications with clear failure reason.
    [Fact]
    public async Task SendPaymentFailedAsync_DispatchesSmsAndPushWithReason()
    {
        var options = CreateMySqlOptions();
        var (customerId, paymentId, referenceCode) = await SeedCompletedPaymentAsync(options, status: "REFUNDED");

        var smsProvider = new ScriptedChannelProvider("SMS", failCount: 0);
        var pushProvider = new ScriptedChannelProvider("PUSH", failCount: 0);

        await using var db = new PayLinkDbContext(options);
        var service = new NotificationService(
            db,
            new INotificationChannelProvider[] { smsProvider, pushProvider },
            new AuditLogService(db),
            new StaticOptionsMonitor<NotificationOptions>(new NotificationOptions { MaxRetries = 3, RetryDelayMs = 0 }),
            NullLogger<NotificationService>.Instance);

        var results = await service.SendPaymentFailedAsync(new PaymentFailedEvent(
            paymentId,
            referenceCode,
            customerId,
            null,
            Guid.NewGuid(),
            202.50m,
            "AquaCo rejected overpayment",
            DateTimeOffset.UtcNow));

        Assert.Equal(2, results.Count);
        Assert.All(results, r =>
        {
            Assert.Equal("SENT", r.Status);
            Assert.Contains("AquaCo rejected overpayment", r.Message);
        });
    }

    // Observer isolation: a throwing observer never breaks event publication or subsequent observers.
    [Fact]
    public async Task InProcessPaymentEventPublisher_IsolatesThrowingObserver()
    {
        var throwingObserver = new ThrowingPaymentEventObserver();
        var recordingObserver = new RecordingPaymentEventObserver();
        var publisher = new InProcessPaymentEventPublisher(
            new IPaymentEventObserver[] { throwingObserver, recordingObserver },
            NullLogger<InProcessPaymentEventPublisher>.Instance);

        var evt = new PaymentCompletedEvent(
            Guid.NewGuid(),
            "PAY-OBS-1",
            Guid.NewGuid(),
            null,
            Guid.NewGuid(),
            50m,
            2.5m,
            52.5m,
            0m,
            "REF-1",
            DateTimeOffset.UtcNow);

        await publisher.PublishPaymentCompletedAsync(evt);

        Assert.Single(recordingObserver.CompletedEvents);
    }

    private static DbContextOptions<PayLinkDbContext> CreateMySqlOptions()
    {
        var connectionString = Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(connectionString), "PAYLINK_TEST_CONNECTION is missing.");

        return new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(connectionString!, new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;
    }

    private static async Task<(Guid CustomerId, Guid PaymentId, string ReferenceCode)> SeedCompletedPaymentAsync(
        DbContextOptions<PayLinkDbContext> options,
        string status = "COMPLETED")
    {
        var now = DateTime.UtcNow;
        var suffix = Guid.NewGuid().ToString("N");
        var customerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var referenceCode = $"PAY-NOTIF-{suffix[..8].ToUpperInvariant()}";

        await using var db = new PayLinkDbContext(options);

        var user = new User
        {
            Id = customerId,
            FullName = "Notif Test Customer",
            Phone = $"015{suffix[..8]}",
            Email = $"notif-{suffix}@test.local",
            PasswordHash = "hash",
            Status = "ACTIVE",
            CreatedAt = now,
            UpdatedAt = now
        };
        db.Users.Add(user);
        db.Customers.Add(new Customer { UserId = customerId, VerificationLevel = "BASIC" });
        db.Wallets.Add(new Wallet
        {
            Id = walletId,
            OwnerUserId = customerId,
            WalletType = "CUSTOMER",
            Currency = "EGP",
            AvailableBalance = 500m,
            HeldBalance = 0m,
            UpdatedAt = now
        });
        db.Billers.Add(new Biller
        {
            Id = billerId,
            Code = $"BLR_{suffix[..8].ToUpperInvariant()}",
            Name = "Test Biller",
            Protocol = "REST_SYNC",
            EndpointUrl = "http://mock-electroco:8080",
            TimeoutSeconds = 10,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        });
        db.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Code = $"SVC_{suffix[..8].ToUpperInvariant()}",
            Name = "Test Service",
            MinAmount = 5m,
            MaxAmount = 10000m,
            IsActive = true,
            CreatedAt = now
        });
        db.Payments.Add(new Payment
        {
            Id = paymentId,
            ReferenceCode = referenceCode,
            IdempotencyKey = $"idem-{suffix}",
            RequestPayloadHash = suffix,
            CustomerId = customerId,
            WalletId = walletId,
            ServiceId = serviceId,
            BillAmount = 350m,
            FeeAmount = 2.50m,
            TotalAmount = 352.50m,
            CommissionAmount = 0m,
            Status = status,
            BillerReference = $"ELC-{suffix[..6]}",
            CreatedAt = now,
            UpdatedAt = now
        });

        await db.SaveChangesAsync();
        return (customerId, paymentId, referenceCode);
    }

    private sealed class ScriptedChannelProvider : INotificationChannelProvider
    {
        private readonly int _failCount;
        public string Channel { get; }
        public int Calls { get; private set; }

        public ScriptedChannelProvider(string channel, int failCount)
        {
            Channel = channel;
            _failCount = failCount;
        }

        public Task<NotificationDeliveryResult> SendAsync(
            Guid recipientUserId,
            string recipientAddress,
            string message,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Calls <= _failCount)
            {
                return Task.FromResult(new NotificationDeliveryResult(false, $"{Channel} provider 503 outage (attempt {Calls})"));
            }

            return Task.FromResult(new NotificationDeliveryResult(true));
        }
    }

    private sealed class ThrowingPaymentEventObserver : IPaymentEventObserver
    {
        public Task OnPaymentCompletedAsync(PaymentCompletedEvent paymentEvent, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated observer failure.");

        public Task OnPaymentFailedAsync(PaymentFailedEvent paymentEvent, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated observer failure.");

        public Task OnRefundCompletedAsync(RefundCompletedEvent refundEvent, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated observer failure.");
    }

    private sealed class RecordingPaymentEventObserver : IPaymentEventObserver
    {
        public List<PaymentCompletedEvent> CompletedEvents { get; } = new();

        public Task OnPaymentCompletedAsync(PaymentCompletedEvent paymentEvent, CancellationToken cancellationToken = default)
        {
            CompletedEvents.Add(paymentEvent);
            return Task.CompletedTask;
        }

        public Task OnPaymentFailedAsync(PaymentFailedEvent paymentEvent, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task OnRefundCompletedAsync(RefundCompletedEvent refundEvent, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class StaticOptionsMonitor<T> : IOptionsMonitor<T>
    {
        public StaticOptionsMonitor(T currentValue) => CurrentValue = currentValue;
        public T CurrentValue { get; }
        public T Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
