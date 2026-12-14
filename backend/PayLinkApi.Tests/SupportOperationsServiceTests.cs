
using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.AccountsWallet.Services;
using Xunit;

// Integration tests for customer support blocking and unblocking.
public class SupportOperationsServiceTests
{
    [Fact]
    public async Task BlockCustomerAsync_ValidRequest_BlocksAndAuditsCustomer()
    {
        var options = CreateTestOptions();
        var (customerId, supportId) =
            await CreateCustomerAndSupportAsync(options);

        await using (var db = new PayLinkDbContext(options))
        {
            var service = new SupportOperationsService(db);

            var result = await service.BlockCustomerAsync(
                customerId,
                supportId,
                "Suspicious activity");

            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.Equal(customerId, result.Data);
        }

        await using var verificationDb = new PayLinkDbContext(options);

        var customer = await verificationDb.Customers
            .SingleAsync(c => c.UserId == customerId);

        var user = await verificationDb.Users
            .SingleAsync(u => u.Id == customerId);

        Assert.Equal("Suspicious activity", customer.ManualBlockReason);

        // Manual blocking must not disable customer login.
        Assert.Equal("ACTIVE", user.Status);

        var audit = await verificationDb.AuditLogs
            .SingleAsync(a =>
                a.EntityId == customerId &&
                a.Action == "CUSTOMER_PAYMENT_BLOCKED");

        Assert.Equal(supportId, audit.ActorUserId);
        Assert.Equal("SUPPORT", audit.ActorType);
    }

    [Fact]
    public async Task BlockCustomerAsync_AlreadyBlocked_ReturnsConflict()
    {
        var options = CreateTestOptions();

        var (customerId, supportId) =
            await CreateCustomerAndSupportAsync(
                options,
                manualBlockReason: "Existing restriction");

        await using var db = new PayLinkDbContext(options);

        var service = new SupportOperationsService(db);

        var result = await service.BlockCustomerAsync(
            customerId,
            supportId,
            "Another reason");

        Assert.False(result.IsSuccess);
        Assert.Equal("ALREADY_BLOCKED", result.ErrorCode);
    }

    [Fact]
    public async Task UnblockCustomerAsync_ValidRequest_ClearsManualBlockOnly()
    {
        var options = CreateTestOptions();
        var velocityBlock = DateTime.UtcNow.AddMinutes(10);

        var (customerId, supportId) =
            await CreateCustomerAndSupportAsync(
                options,
                manualBlockReason: "Suspicious activity",
                velocityBlockedUntil: velocityBlock);

        await using (var db = new PayLinkDbContext(options))
        {
            var service = new SupportOperationsService(db);

            var result = await service.UnblockCustomerAsync(
                customerId,
                supportId,
                "Issue resolved");

            Assert.True(result.IsSuccess, result.ErrorMessage);
        }

        await using var verificationDb = new PayLinkDbContext(options);

        var customer = await verificationDb.Customers
            .SingleAsync(c => c.UserId == customerId);

        Assert.Null(customer.ManualBlockReason);

        // Unblocking manually must not remove an automatic velocity restriction.
        Assert.NotNull(customer.VelocityBlockedUntil);

        // Compare at MySQL DATETIME(6) microsecond precision.
        Assert.Equal(
            velocityBlock.Ticks / 10,
            customer.VelocityBlockedUntil!.Value.Ticks / 10);

        var audit = await verificationDb.AuditLogs
            .SingleAsync(a =>
                a.EntityId == customerId &&
                a.Action == "CUSTOMER_PAYMENT_UNBLOCKED");

        Assert.Equal(supportId, audit.ActorUserId);
        Assert.Equal("SUPPORT", audit.ActorType);
    }

    [Fact]
    public async Task UnblockCustomerAsync_NotBlocked_ReturnsConflict()
    {
        var options = CreateTestOptions();

        var (customerId, supportId) =
            await CreateCustomerAndSupportAsync(options);

        await using var db = new PayLinkDbContext(options);

        var service = new SupportOperationsService(db);

        var result = await service.UnblockCustomerAsync(
            customerId,
            supportId,
            null);

        Assert.False(result.IsSuccess);
        Assert.Equal("NOT_MANUALLY_BLOCKED", result.ErrorCode);
    }

    // Creates a customer and a support employee for integration tests.
    private static async Task<(Guid CustomerId, Guid SupportId)>
        CreateCustomerAndSupportAsync(
            DbContextOptions<PayLinkDbContext> options,
            string? manualBlockReason = null,
            DateTime? velocityBlockedUntil = null)
    {
        var customerId = Guid.NewGuid();
        var supportId = Guid.NewGuid();

        await using var db = new PayLinkDbContext(options);

        db.Users.AddRange(
            CreateUser(customerId, "customer"),
            CreateUser(supportId, "support"));

        db.Customers.Add(new Customer
        {
            UserId = customerId,
            VerificationLevel = "BASIC",
            ManualBlockReason = manualBlockReason,
            VelocityBlockedUntil = velocityBlockedUntil
        });

        db.SupportEmployees.Add(new SupportEmployee
        {
            UserId = supportId,
            SupportTier = "L1"
        });

        await db.SaveChangesAsync();

        return (customerId, supportId);
    }

    // Creates a unique active test user.
    private static User CreateUser(Guid id, string type)
    {
        return new User
        {
            Id = id,
            FullName = $"Test {type}",
            Phone = $"01{Guid.NewGuid().ToString("N")[..9]}",
            Email = $"{type}-{id:N}@test.local",
            PasswordHash = "test-hash",
            Status = "ACTIVE",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
    }

    // Configures the isolated MySQL integration-test database.
    private static DbContextOptions<PayLinkDbContext> CreateTestOptions()
    {
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        return new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;
    }
}
