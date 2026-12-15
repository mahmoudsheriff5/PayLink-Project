
using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.FraudChecks.Entities;
using PayLinkApi.Modules.FraudChecks.Services;
using PayLinkApi.Modules.PaymentProcessing.Entities;
using Pomelo.EntityFrameworkCore.MySql.Infrastructure;
using Xunit;

// Tests fraud validation against the isolated MySQL test database.
public class FraudCheckServiceTests
{
    private record TestCustomer(Guid UserId, Guid WalletId);

    private static DbContextOptions<PayLinkDbContext> CreateOptions()
    {
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(
            string.IsNullOrWhiteSpace(connectionString),
            "PAYLINK_TEST_CONNECTION environment variable is missing.");

        return new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;
    }

    // Creates an isolated user, customer, wallet, and verification-level limit configuration.
    private static async Task<TestCustomer> CreateCustomerAsync(
        DbContextOptions<PayLinkDbContext> options,
        decimal dailyLimit = 1000m,
        decimal singleTxMin = 10m,
        decimal singleTxMax = 500m,
        int velocityMaxCount = 5,
        int velocityWindowSec = 60,
        int velocityBlockMin = 5,
        string? manualBlockReason = null,
        DateTime? velocityBlockedUntil = null)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var verificationLevel = "TEST" + suffix[..8];

        var user = new User
        {
            Id = Guid.NewGuid(),
            FullName = "Fraud Test User",
            Phone = "+201" + suffix[..10],
            Email = $"fraud-{suffix}@test.local",
            PasswordHash = "test-hash",
            Status = "ACTIVE"
        };

        var customer = new Customer
        {
            UserId = user.Id,
            User = user,
            VerificationLevel = verificationLevel,
            ManualBlockReason = manualBlockReason,
            VelocityBlockedUntil = velocityBlockedUntil
        };

        var wallet = new Wallet
        {
            Id = Guid.NewGuid(),
            OwnerUserId = user.Id,
            WalletType = "CUSTOMER",
            Currency = "EGP",
            AvailableBalance = 1000m,
            HeldBalance = 0m
        };

        var limitConfig = new SystemLimitConfig
        {
            VerificationLevel = verificationLevel,
            SingleTxMinEgp = singleTxMin,
            SingleTxMaxEgp = singleTxMax,
            DailyLimitEgp = dailyLimit,
            VelocityMaxCount = velocityMaxCount,
            VelocityWindowSec = velocityWindowSec,
            VelocityBlockMin = velocityBlockMin
        };

        await using var db = new PayLinkDbContext(options);

        db.Users.Add(user);
        db.Customers.Add(customer);
        db.Wallets.Add(wallet);
        db.SystemLimitConfigs.Add(limitConfig);

        await db.SaveChangesAsync();

        return new TestCustomer(user.Id, wallet.Id);
    }

    // Adds a complete hold to the ledger for a payment.
    private static async Task AddHoldAsync(
        DbContextOptions<PayLinkDbContext> options,
        Guid walletId,
        Guid paymentId,
        decimal amount)
    {
        await using var db = new PayLinkDbContext(options);

        if (!await db.Payments.AnyAsync(p => p.Id == paymentId))
        {
            var customerId = await db.Wallets
                .Where(w => w.Id == walletId)
                .Select(w => w.OwnerUserId!.Value)
                .SingleAsync();

            db.Payments.Add(new Payment
            {
                Id = paymentId,
                ReferenceCode = $"PAY-{paymentId:N}"[..20],
                IdempotencyKey = $"fraud-test-pay-{paymentId:N}",
                RequestPayloadHash = new string('0', 64),
                CustomerId = customerId,
                WalletId = walletId,
                ServiceId = Guid.NewGuid(),
                BillAmount = amount,
                FeeAmount = 0m,
                TotalAmount = amount,
                CommissionAmount = 0m,
                Status = "FUNDS_HELD"
            });
        }

        db.LedgerEntries.AddRange(
            new LedgerEntry
            {
                WalletId = walletId,
                PaymentId = paymentId,
                EntryType = "HOLD",
                BalanceBucket = "AVAILABLE",
                Amount = -amount,
                IdempotencyKey = $"test-hold-a-{Guid.NewGuid():N}"
            },
            new LedgerEntry
            {
                WalletId = walletId,
                PaymentId = paymentId,
                EntryType = "HOLD",
                BalanceBucket = "HELD",
                Amount = amount,
                IdempotencyKey = $"test-hold-h-{Guid.NewGuid():N}"
            });

        await db.SaveChangesAsync();
    }

    // Adds a capture or release outcome to an existing hold.
    private static async Task AddOutcomeAsync(
        DbContextOptions<PayLinkDbContext> options,
        Guid walletId,
        Guid paymentId,
        decimal amount,
        bool capture)
    {
        await using var db = new PayLinkDbContext(options);

        if (capture)
        {
            db.LedgerEntries.Add(new LedgerEntry
            {
                WalletId = walletId,
                PaymentId = paymentId,
                EntryType = "CAPTURE",
                BalanceBucket = "HELD",
                Amount = -amount,
                IdempotencyKey = $"test-capture-{Guid.NewGuid():N}"
            });
        }
        else
        {
            db.LedgerEntries.AddRange(
                new LedgerEntry
                {
                    WalletId = walletId,
                    PaymentId = paymentId,
                    EntryType = "RELEASE_HOLD",
                    BalanceBucket = "AVAILABLE",
                    Amount = amount,
                    IdempotencyKey = $"test-release-a-{Guid.NewGuid():N}"
                },
                new LedgerEntry
                {
                    WalletId = walletId,
                    PaymentId = paymentId,
                    EntryType = "RELEASE_HOLD",
                    BalanceBucket = "HELD",
                    Amount = -amount,
                    IdempotencyKey = $"test-release-h-{Guid.NewGuid():N}"
                });
        }

        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task EvaluateAsync_NonexistentCustomer_RejectsRequest()
    {
        var options = CreateOptions();

        var service = new FraudCheckService(
            new PayLinkDbContext(options));

        var result = await service.EvaluateAsync(
            Guid.NewGuid(), 100m);

        Assert.False(result.Passed);
        Assert.Equal("CUSTOMER_NOT_FOUND", result.Reason);
    }

    [Fact]
    public async Task EvaluateAsync_InvalidAmount_RejectsWithoutRecordingAttempt()
    {
        var options = CreateOptions();
        var customer = await CreateCustomerAsync(options);

        await using var db = new PayLinkDbContext(options);
        var service = new FraudCheckService(db);

        var result = await service.EvaluateAsync(
            customer.UserId, 0m);

        Assert.False(result.Passed);
        Assert.Equal("INVALID_AMOUNT", result.Reason);

        var attempts = await db.AuditLogs.CountAsync(a =>
            a.EntityId == customer.UserId &&
            a.Action == "PAYMENT_ATTEMPT");

        Assert.Equal(0, attempts);
    }

    [Fact]
    public async Task EvaluateAsync_ManuallyBlockedCustomer_RejectsRequest()
    {
        var options = CreateOptions();

        var customer = await CreateCustomerAsync(
            options,
            manualBlockReason: "Suspicious activity");

        await using var db = new PayLinkDbContext(options);
        var service = new FraudCheckService(db);

        var result = await service.EvaluateAsync(
            customer.UserId, 100m);

        Assert.False(result.Passed);
        Assert.Equal("CUSTOMER_MANUALLY_BLOCKED", result.Reason);

        // The rejected attempt must still be recorded.
        Assert.True(await db.AuditLogs.AnyAsync(a =>
            a.EntityId == customer.UserId &&
            a.Action == "PAYMENT_ATTEMPT"));
    }

    [Fact]
    public async Task EvaluateAsync_AmountOutsideSingleTransactionLimits_RejectsRequest()
    {
        var options = CreateOptions();
        var customer = await CreateCustomerAsync(options);

        await using var db = new PayLinkDbContext(options);
        var service = new FraudCheckService(db);

        var belowMinimum = await service.EvaluateAsync(
            customer.UserId, 5m);

        Assert.False(belowMinimum.Passed);
        Assert.Equal("AMOUNT_BELOW_MINIMUM", belowMinimum.Reason);

        var aboveMaximum = await service.EvaluateAsync(
            customer.UserId, 600m);

        Assert.False(aboveMaximum.Passed);
        Assert.Equal("AMOUNT_ABOVE_MAXIMUM", aboveMaximum.Reason);
    }

    [Fact]
    public async Task EvaluateAsync_CapturedPayments_CountTowardDailyLimit()
    {
        var options = CreateOptions();

        var customer = await CreateCustomerAsync(
            options,
            dailyLimit: 1000m,
            singleTxMax: 2000m);

        var paymentId = Guid.NewGuid();

        await AddHoldAsync(
            options, customer.WalletId, paymentId, 400m);

        await AddOutcomeAsync(
            options, customer.WalletId, paymentId, 400m,
            capture: true);

        await using var db = new PayLinkDbContext(options);
        var service = new FraudCheckService(db);

        var result = await service.EvaluateAsync(
            customer.UserId, 700m);

        Assert.False(result.Passed);
        Assert.Equal("DAILY_LIMIT_EXCEEDED", result.Reason);
    }

    [Fact]
    public async Task EvaluateAsync_ActiveHolds_CountTowardDailyLimit()
    {
        var options = CreateOptions();

        var customer = await CreateCustomerAsync(
            options,
            dailyLimit: 1000m,
            singleTxMax: 2000m);

        await AddHoldAsync(
            options, customer.WalletId, Guid.NewGuid(), 400m);

        await using var db = new PayLinkDbContext(options);
        var service = new FraudCheckService(db);

        var result = await service.EvaluateAsync(
            customer.UserId, 700m);

        Assert.False(result.Passed);
        Assert.Equal("DAILY_LIMIT_EXCEEDED", result.Reason);
    }

    [Fact]
    public async Task EvaluateAsync_ReleasedHolds_DoNotCountTowardDailyLimit()
    {
        var options = CreateOptions();

        var customer = await CreateCustomerAsync(
            options,
            dailyLimit: 1000m,
            singleTxMax: 2000m);

        var paymentId = Guid.NewGuid();

        await AddHoldAsync(
            options, customer.WalletId, paymentId, 400m);

        await AddOutcomeAsync(
            options, customer.WalletId, paymentId, 400m,
            capture: false);

        await using var db = new PayLinkDbContext(options);
        var service = new FraudCheckService(db);

        var result = await service.EvaluateAsync(
            customer.UserId, 700m);

        Assert.True(result.Passed, result.Reason);
    }

    [Fact]
    public async Task EvaluateAsync_CapturedHold_IsCountedOnlyOnce()
    {
        var options = CreateOptions();

        var customer = await CreateCustomerAsync(
            options,
            dailyLimit: 1000m,
            singleTxMax: 2000m);

        var paymentId = Guid.NewGuid();

        await AddHoldAsync(
            options, customer.WalletId, paymentId, 400m);

        await AddOutcomeAsync(
            options, customer.WalletId, paymentId, 400m,
            capture: true);

        await using var db = new PayLinkDbContext(options);
        var service = new FraudCheckService(db);

        // 400 captured + 300 new = 700, so this must pass.
        var result = await service.EvaluateAsync(
            customer.UserId, 300m);

        Assert.True(result.Passed, result.Reason);
    }

    [Fact]
    public async Task EvaluateAsync_SixthAttempt_TriggersVelocityBlock()
    {
        var options = CreateOptions();

        var customer = await CreateCustomerAsync(
            options,
            dailyLimit: 10000m,
            velocityMaxCount: 5,
            velocityWindowSec: 60,
            velocityBlockMin: 5);

        await using var db = new PayLinkDbContext(options);
        var service = new FraudCheckService(db);

        // The first five attempts are within the configured maximum.
        for (var i = 0; i < 5; i++)
        {
            var result = await service.EvaluateAsync(
                customer.UserId, 20m);

            Assert.True(result.Passed, result.Reason);
        }

        // The sixth attempt exceeds the configured maximum.
        var sixthAttempt = await service.EvaluateAsync(
            customer.UserId, 20m);

        Assert.False(sixthAttempt.Passed);
        Assert.Equal(
            "VELOCITY_LIMIT_EXCEEDED",
            sixthAttempt.Reason);

        var blockedUntil = await db.Customers
            .Where(c => c.UserId == customer.UserId)
            .Select(c => c.VelocityBlockedUntil)
            .SingleAsync();

        Assert.NotNull(blockedUntil);
        Assert.True(blockedUntil > DateTime.UtcNow);

        // Further attempts are rejected without extending the existing block.
        var blockedAttempt = await service.EvaluateAsync(
            customer.UserId, 20m);

        Assert.False(blockedAttempt.Passed);
        Assert.Equal("VELOCITY_BLOCKED", blockedAttempt.Reason);

        var blockedUntilAfterRetry = await db.Customers
            .Where(c => c.UserId == customer.UserId)
            .Select(c => c.VelocityBlockedUntil)
            .SingleAsync();

        Assert.Equal(blockedUntil, blockedUntilAfterRetry);
    }
}
