using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.FraudChecks.DTOs;
using PayLinkApi.Modules.FraudChecks.Entities;
using PayLinkApi.Modules.FraudChecks.Services;


// Tests administrator system-limit management against the isolated MySQL test database.
public class AdminSystemLimitsServiceTests
{
    // Creates the MySQL connection used by the integration tests.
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

    // Creates a user with an administrator profile.
    private static async Task<Guid> CreateAdminAsync(
        DbContextOptions<PayLinkDbContext> options)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var adminId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        var user = new User
        {
            Id = adminId,
            FullName = "Test Administrator",
            Phone = "+201" + suffix[..10],
            Email = $"admin-{suffix}@test.local",
            PasswordHash = "test-hash",
            Status = "ACTIVE",
            CreatedAt = now,
            UpdatedAt = now
        };

        var admin = new Admin
        {
            UserId = adminId,
            Department = "Testing"
        };

        await using var db = new PayLinkDbContext(options);

        db.Users.Add(user);
        db.Admins.Add(admin);

        await db.SaveChangesAsync();

        return adminId;
    }

    // Creates a unique system-limit configuration for a test.
    private static async Task<(Guid Id, string Level)> CreateConfigAsync(
        DbContextOptions<PayLinkDbContext> options,
        string? verificationLevel = null)
    {
        var suffix = Guid.NewGuid().ToString("N");

        var level = verificationLevel ?? "TEST" + suffix[..8];

        var config = new SystemLimitConfig
        {
            VerificationLevel = level,
            SingleTxMinEgp = 5m,
            SingleTxMaxEgp = 500m,
            DailyLimitEgp = 1000m,
            VelocityMaxCount = 5,
            VelocityWindowSec = 60,
            VelocityBlockMin = 10,
            UpdatedAt = DateTime.UtcNow
        };

        await using var db = new PayLinkDbContext(options);

        db.SystemLimitConfigs.Add(config);

        await db.SaveChangesAsync();

        return (config.Id, level);
    }

    // Builds a valid update request for a configuration.
    private static UpdateSystemLimitsRequest ValidRequest(string level)
    {
        return new UpdateSystemLimitsRequest
        {
            VerificationLevel = level,
            SingleTxMinEgp = 10m,
            SingleTxMaxEgp = 900m,
            DailyLimitEgp = 2000m,
            VelocityMaxCount = 6,
            VelocityWindowSec = 120,
            VelocityBlockMin = 15
        };
    }

    [Fact]
    public async Task GetAllAsync_ValidAdmin_ReturnsConfigurations()
    {
        var options = CreateOptions();

        var adminId = await CreateAdminAsync(options);

        var suffix = Guid.NewGuid().ToString("N");

        var firstLevel = "A" + suffix[..8];
        var lastLevel = "Z" + suffix[..8];

        await CreateConfigAsync(options, lastLevel);
        await CreateConfigAsync(options, firstLevel);

        await using var db = new PayLinkDbContext(options);

        var service = new AdminSystemLimitsService(db);

        var result = await service.GetAllAsync(adminId);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.NotNull(result.Data);

        var returnedLevels = result.Data!
            .Where(config =>
                config.VerificationLevel == firstLevel ||
                config.VerificationLevel == lastLevel)
            .Select(config => config.VerificationLevel)
            .ToList();

        Assert.Equal(
            new[] { firstLevel, lastLevel },
            returnedLevels);
    }

    [Fact]
    public async Task UpdateAsync_ValidRequest_UpdatesConfigAndCreatesAuditLog()
    {
        var options = CreateOptions();

        var adminId = await CreateAdminAsync(options);

        var (configId, level) = await CreateConfigAsync(options);

        await using (var db = new PayLinkDbContext(options))
        {
            var service = new AdminSystemLimitsService(db);

            var request = ValidRequest(
                $" {level.ToLowerInvariant()} ");

            var result = await service.UpdateAsync(adminId, request);

            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.NotNull(result.Data);

            Assert.Equal(level, result.Data!.VerificationLevel);
            Assert.Equal(10m, result.Data.SingleTxMinEgp);
            Assert.Equal(900m, result.Data.SingleTxMaxEgp);
            Assert.Equal(2000m, result.Data.DailyLimitEgp);
            Assert.Equal(6, result.Data.VelocityMaxCount);
            Assert.Equal(120, result.Data.VelocityWindowSec);
            Assert.Equal(15, result.Data.VelocityBlockMin);
        }

        await using var verificationDb =
            new PayLinkDbContext(options);

        // Confirms that the new configuration was persisted.
        var config = await verificationDb.SystemLimitConfigs
            .SingleAsync(config => config.Id == configId);

        Assert.Equal(10m, config.SingleTxMinEgp);
        Assert.Equal(900m, config.SingleTxMaxEgp);
        Assert.Equal(2000m, config.DailyLimitEgp);

        // Confirms that the administrator action was recorded.
        var audit = await verificationDb.AuditLogs
            .SingleAsync(log =>
                log.ActorUserId == adminId &&
                log.Action == "SYSTEM_LIMITS_UPDATED" &&
                log.EntityId == configId);

        Assert.Equal("ADMIN", audit.ActorType);
        Assert.Equal("SYSTEM_LIMIT_CONFIG", audit.EntityType);

        Assert.Contains("oldValues", audit.MetadataJson);
        Assert.Contains("newValues", audit.MetadataJson);
    }

    [Fact]
    public async Task UpdateAsync_InvalidLimits_ReturnsInvalidInput()
    {
        var options = CreateOptions();

        var adminId = await CreateAdminAsync(options);

        var (configId, level) = await CreateConfigAsync(options);

        await using var db = new PayLinkDbContext(options);

        var service = new AdminSystemLimitsService(db);

        var request = ValidRequest(level);

        // Invalid because the maximum is smaller than the minimum.
        request.SingleTxMinEgp = 100m;
        request.SingleTxMaxEgp = 50m;

        // Invalid because velocity count must be positive.
        request.VelocityMaxCount = 0;

        var result = await service.UpdateAsync(adminId, request);

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_INPUT", result.ErrorCode);

        // Confirms that invalid input did not change the configuration.
        await using var verificationDb =
            new PayLinkDbContext(options);

        var config = await verificationDb.SystemLimitConfigs
            .SingleAsync(config => config.Id == configId);

        Assert.Equal(5m, config.SingleTxMinEgp);
        Assert.Equal(500m, config.SingleTxMaxEgp);

        // Invalid updates must not create audit records.
        Assert.False(await verificationDb.AuditLogs.AnyAsync(log =>
            log.ActorUserId == adminId &&
            log.Action == "SYSTEM_LIMITS_UPDATED" &&
            log.EntityId == configId));
    }

    [Fact]
    public async Task UpdateAsync_TooManyDecimalPlaces_ReturnsInvalidInput()
    {
        var options = CreateOptions();

        var adminId = await CreateAdminAsync(options);

        var (_, level) = await CreateConfigAsync(options);

        await using var db = new PayLinkDbContext(options);

        var service = new AdminSystemLimitsService(db);

        var request = ValidRequest(level);

        request.SingleTxMinEgp = 1.001m;

        var result = await service.UpdateAsync(adminId, request);

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_INPUT", result.ErrorCode);
    }

    [Fact]
    public async Task UpdateAsync_UnknownVerificationLevel_ReturnsNotFound()
    {
        var options = CreateOptions();

        var adminId = await CreateAdminAsync(options);

        await using var db = new PayLinkDbContext(options);

        var service = new AdminSystemLimitsService(db);

        var request = ValidRequest("UNKNOWN_LEVEL");

        var result = await service.UpdateAsync(adminId, request);

        Assert.False(result.IsSuccess);

        Assert.Equal(
            "SYSTEM_LIMIT_CONFIG_NOT_FOUND",
            result.ErrorCode);
    }

    [Fact]
    public async Task UpdateAsync_MissingAdminProfile_ReturnsAdminNotFound()
    {
        var options = CreateOptions();

        var missingAdminId = Guid.NewGuid();

        var (_, level) = await CreateConfigAsync(options);

        await using var db = new PayLinkDbContext(options);

        var service = new AdminSystemLimitsService(db);

        var result = await service.UpdateAsync(
            missingAdminId,
            ValidRequest(level));

        Assert.False(result.IsSuccess);
        Assert.Equal("ADMIN_NOT_FOUND", result.ErrorCode);
    }

    [Fact]
    public async Task GetAllAsync_MissingAdminProfile_ReturnsAdminNotFound()
    {
        var options = CreateOptions();

        var missingAdminId = Guid.NewGuid();

        await using var db = new PayLinkDbContext(options);

        var service = new AdminSystemLimitsService(db);

        var result = await service.GetAllAsync(missingAdminId);

        Assert.False(result.IsSuccess);
        Assert.Equal("ADMIN_NOT_FOUND", result.ErrorCode);
    }
}