using Microsoft.EntityFrameworkCore;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.AccountsWallet.Services;
using PayLinkApi.Modules.PaymentProcessing.Services;

public sealed class RefundRequestServiceTests
{
    [Fact]
    public async Task ApproveAsync_CreditsFullPaymentOnce_WithoutChangingPaymentStatus()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = new PayLinkDbContext(fixture.Options);
        var publisher = new RefundEventPublisher();
        var service = new RefundRequestService(
            db,
            new WalletService(db, new AuditLogService(db)),
            new AuditLogService(db),
            publisher);

        var request = await service.CreateAsync(
            fixture.ReferenceCode,
            fixture.CustomerId,
            "Service was not delivered.");
        Assert.True(request.IsSuccess, request.ErrorMessage);
        Assert.Equal("PENDING_APPROVAL", request.Data!.Status);

        var firstReview = await service.ReviewAsync(
            request.Data.RefundRequestId,
            fixture.SupportId,
            true,
            "Approved after investigation.");
        var duplicateReview = await service.ReviewAsync(
            request.Data.RefundRequestId,
            fixture.SupportId,
            true,
            "Duplicate approval.");

        Assert.True(firstReview.IsSuccess, firstReview.ErrorMessage);
        Assert.True(duplicateReview.IsSuccess, duplicateReview.ErrorMessage);
        Assert.Equal("COMPLETED", duplicateReview.Data!.Status);
        Assert.Equal(1, publisher.PublishedRefunds);

        var wallet = await db.Wallets.AsNoTracking().SingleAsync(item => item.Id == fixture.WalletId);
        var payment = await db.Payments.AsNoTracking().SingleAsync(item => item.Id == fixture.PaymentId);
        var ledgerEntries = await db.LedgerEntries
            .AsNoTracking()
            .Where(item => item.PaymentId == fixture.PaymentId && item.EntryType == "REFUND")
            .ToListAsync();

        Assert.Equal(152.50m, wallet.AvailableBalance);
        Assert.Equal("COMPLETED", payment.Status);
        Assert.Single(ledgerEntries);
        Assert.Equal(102.50m, ledgerEntries[0].Amount);
    }

    [Fact]
    public async Task RejectAsync_DoesNotCreditWallet()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = new PayLinkDbContext(fixture.Options);
        var publisher = new RefundEventPublisher();
        var service = new RefundRequestService(
            db,
            new WalletService(db, new AuditLogService(db)),
            new AuditLogService(db),
            publisher);

        var request = await service.CreateAsync(
            fixture.ReferenceCode,
            fixture.CustomerId,
            "Incorrect bill amount.");
        Assert.True(request.IsSuccess, request.ErrorMessage);

        var rejected = await service.ReviewAsync(
            request.Data!.RefundRequestId,
            fixture.SupportId,
            false,
            "Evidence does not support a refund.");

        Assert.True(rejected.IsSuccess, rejected.ErrorMessage);
        Assert.Equal("REJECTED", rejected.Data!.Status);
        Assert.Equal(0, publisher.PublishedRefunds);
        Assert.Equal(50m, await db.Wallets
            .AsNoTracking()
            .Where(item => item.Id == fixture.WalletId)
            .Select(item => item.AvailableBalance)
            .SingleAsync());
        Assert.Empty(await db.LedgerEntries
            .Where(item => item.PaymentId == fixture.PaymentId && item.EntryType == "REFUND")
            .ToListAsync());
    }

    private static async Task<RefundFixture> CreateFixtureAsync()
    {
        var connectionString = Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");
        Assert.False(
            string.IsNullOrWhiteSpace(connectionString),
            "PAYLINK_TEST_CONNECTION environment variable is missing.");

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var now = DateTime.UtcNow;
        var customerId = Guid.NewGuid();
        var supportId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var referenceCode = $"PAY-{paymentId:N}";
        var suffix = Guid.NewGuid().ToString("N");

        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Users.AddRange(
                new User
                {
                    Id = customerId,
                    FullName = "Refund Test Customer",
                    Phone = $"015{suffix[..8]}",
                    Email = $"refund-customer-{suffix}@test.local",
                    PasswordHash = "test-hash",
                    Status = "ACTIVE",
                    CreatedAt = now,
                    UpdatedAt = now
                },
                new User
                {
                    Id = supportId,
                    FullName = "Refund Test Support",
                    Phone = $"016{suffix[..8]}",
                    Email = $"refund-support-{suffix}@test.local",
                    PasswordHash = "test-hash",
                    Status = "ACTIVE",
                    CreatedAt = now,
                    UpdatedAt = now
                });
            setupDb.Customers.Add(new Customer
            {
                UserId = customerId,
                VerificationLevel = "BASIC"
            });
            setupDb.SupportEmployees.Add(new SupportEmployee
            {
                UserId = supportId,
                SupportTier = "TIER_1"
            });
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                OwnerUserId = customerId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 50m,
                HeldBalance = 0m,
                UpdatedAt = now
            });
            setupDb.Payments.Add(new PayLinkApi.Modules.PaymentProcessing.Entities.Payment
            {
                Id = paymentId,
                ReferenceCode = referenceCode,
                IdempotencyKey = $"refund-test-{paymentId:N}",
                RequestPayloadHash = new string('0', 64),
                CustomerId = customerId,
                WalletId = walletId,
                ServiceId = Guid.NewGuid(),
                BillAmount = 100m,
                FeeAmount = 2.50m,
                TotalAmount = 102.50m,
                Status = "COMPLETED",
                CreatedAt = now,
                UpdatedAt = now
            });

            await setupDb.SaveChangesAsync();
        }

        return new RefundFixture(options, customerId, supportId, walletId, paymentId, referenceCode);
    }

    private sealed record RefundFixture(
        DbContextOptions<PayLinkDbContext> Options,
        Guid CustomerId,
        Guid SupportId,
        Guid WalletId,
        Guid PaymentId,
        string ReferenceCode);

    private sealed class RefundEventPublisher : IPaymentEventPublisher
    {
        private readonly HashSet<Guid> _refundIds = [];
        public int PublishedRefunds => _refundIds.Count;

        public Task PublishPaymentCompletedAsync(
            PaymentCompletedEvent paymentEvent,
            CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task PublishPaymentFailedAsync(
            PaymentFailedEvent paymentEvent,
            CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task PublishRefundCompletedAsync(
            RefundCompletedEvent refundEvent,
            CancellationToken cancellationToken = default)
        {
            _refundIds.Add(refundEvent.RefundRequestId);
            return Task.CompletedTask;
        }
    }
}
