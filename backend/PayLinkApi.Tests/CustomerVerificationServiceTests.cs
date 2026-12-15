using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.AccountsWallet.Services;
using PayLink.Shared.Interfaces;
using PayLinkApi.Modules.FraudChecks.Entities;
using Xunit;

// Tests the automatic customer verification rules against the test database.
public class CustomerVerificationServiceTests
{
    private static PayLinkDbContext CreateDbContext()
    {
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                "PAYLINK_TEST_CONNECTION is not configured.");

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        return new PayLinkDbContext(options);
    }

    private sealed class FakePaymentHistoryService : IPaymentHistoryService
    {
        private readonly int _completedPayments;

        public FakePaymentHistoryService(int completedPayments)
        {
            _completedPayments = completedPayments;
        }

        public Task<int> GetCompletedPaymentCountAsync(Guid customerId)
            => Task.FromResult(_completedPayments);
    }

    private static async Task EnsureVerifiedConfigAsync(PayLinkDbContext db)
    {
        var exists = await db.SystemLimitConfigs
            .AnyAsync(c => c.VerificationLevel == "VERIFIED");

        if (exists)
            return;

        db.SystemLimitConfigs.Add(new SystemLimitConfig
        {
            Id = Guid.NewGuid(),
            VerificationLevel = "VERIFIED",
            SingleTxMinEgp = 5m,
            SingleTxMaxEgp = 10000m,
            DailyLimitEgp = 30000m,
            VelocityMaxCount = 5,
            VelocityWindowSec = 60,
            VelocityBlockMin = 10,
            UpdatedAt = DateTime.UtcNow
        });

        await db.SaveChangesAsync();
    }

    private static async Task<Guid> CreateCustomerAsync(
        PayLinkDbContext db,
        int accountAgeDays,
        string verificationLevel = "BASIC")
    {
        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var suffix = id.ToString("N");

        var user = new User
        {
            Id = id,
            FullName = "Verification Test Customer",
            Email = $"verify-{suffix}@test.local",
            Phone = $"01{id.ToString("N")[..9]}",
            PasswordHash = "test-password-hash",
            Status = "ACTIVE",
            CreatedAt = now.AddDays(-accountAgeDays),
            UpdatedAt = now
        };

        var customer = new Customer
        {
            UserId = id,
            VerificationLevel = verificationLevel,
            User = user
        };

        db.Users.Add(user);
        db.Customers.Add(customer);

        await db.SaveChangesAsync();

        return id;
    }

    [Fact]
    public async Task UpgradeAsync_EligibleCustomer_UpgradesAndCreatesAuditLog()
    {
        await using var db = CreateDbContext();
        await EnsureVerifiedConfigAsync(db);

        var customerId = await CreateCustomerAsync(db, 31);

        var service = new CustomerVerificationService(
            db,
            new FakePaymentHistoryService(7));

        var result = await service.UpgradeAsync(customerId);

        Assert.True(result.IsSuccess);
        Assert.Equal(30000m, result.Data);

        var customer = await db.Customers
            .AsNoTracking()
            .SingleAsync(c => c.UserId == customerId);

        Assert.Equal("VERIFIED", customer.VerificationLevel);

        var audit = await db.AuditLogs
            .AsNoTracking()
            .SingleAsync(a =>
                a.EntityId == customerId &&
                a.Action == "CUSTOMER_VERIFICATION_UPGRADED");

        Assert.Equal("SYSTEM_AUTO_VERIFY", audit.ActorType);
        Assert.Null(audit.ActorUserId);
    }

    [Fact]
    public async Task UpgradeAsync_FewerThanSevenCompletedPayments_RejectsUpgrade()
    {
        await using var db = CreateDbContext();

        var customerId = await CreateCustomerAsync(db, 45);

        var service = new CustomerVerificationService(
            db,
            new FakePaymentHistoryService(6));

        var result = await service.UpgradeAsync(customerId);

        Assert.False(result.IsSuccess);
        Assert.Equal("INSUFFICIENT_COMPLETED_PAYMENTS", result.ErrorCode);

        var customer = await db.Customers
            .AsNoTracking()
            .SingleAsync(c => c.UserId == customerId);

        Assert.Equal("BASIC", customer.VerificationLevel);

        Assert.False(await db.AuditLogs.AnyAsync(a =>
            a.EntityId == customerId &&
            a.Action == "CUSTOMER_VERIFICATION_UPGRADED"));
    }

    [Fact]
    public async Task UpgradeAsync_AccountYoungerThanThirtyDays_RejectsUpgrade()
    {
        await using var db = CreateDbContext();

        var customerId = await CreateCustomerAsync(db, 12);

        var service = new CustomerVerificationService(
            db,
            new FakePaymentHistoryService(10));

        var result = await service.UpgradeAsync(customerId);

        Assert.False(result.IsSuccess);
        Assert.Equal("INSUFFICIENT_ACCOUNT_AGE", result.ErrorCode);

        var customer = await db.Customers
            .AsNoTracking()
            .SingleAsync(c => c.UserId == customerId);

        Assert.Equal("BASIC", customer.VerificationLevel);

        Assert.False(await db.AuditLogs.AnyAsync(a =>
            a.EntityId == customerId &&
            a.Action == "CUSTOMER_VERIFICATION_UPGRADED"));
    }

    [Fact]
    public async Task UpgradeAsync_AlreadyVerifiedCustomer_RejectsUpgrade()
    {
        await using var db = CreateDbContext();

        var customerId = await CreateCustomerAsync(
            db,
            45,
            "VERIFIED");

        var service = new CustomerVerificationService(
            db,
            new FakePaymentHistoryService(10));

        var result = await service.UpgradeAsync(customerId);

        Assert.False(result.IsSuccess);
        Assert.Equal("ALREADY_VERIFIED", result.ErrorCode);

        var customer = await db.Customers
            .AsNoTracking()
            .SingleAsync(c => c.UserId == customerId);

        Assert.Equal("VERIFIED", customer.VerificationLevel);

        Assert.False(await db.AuditLogs.AnyAsync(a =>
            a.EntityId == customerId &&
            a.Action == "CUSTOMER_VERIFICATION_UPGRADED"));
    }
}