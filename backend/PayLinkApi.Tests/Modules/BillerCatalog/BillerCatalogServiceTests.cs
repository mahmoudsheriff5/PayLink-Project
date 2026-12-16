using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.BillerCatalog.DTOs;
using PayLinkApi.Modules.BillerCatalog.Services;

namespace PayLinkApi.Tests.Modules.BillerCatalog;

public sealed class BillerCatalogServiceTests
{
    [Fact]
    public async Task CreateBillerAsync_CreatesBillerServicesFields_AndWritesAuditLog()
    {
        await using var db = CreateInMemoryDb();
        var adminId = await SeedAdminAsync(db);
        var service = new BillerCatalogService(db, new AuditLogService(db));

        var result = await service.CreateBillerAsync(
            adminId,
            new CreateBillerRequestDto(
                "gasco",
                "GasCo Utilities",
                "REST_SYNC",
                "https://gasco.example.local",
                10,
                "{\"version\":\"v1\"}",
                true,
                [
                    new CreateBillerServiceRequestDto(
                        "GAS_BILL",
                        "Gas Bill Payment",
                        10m,
                        5000m,
                        true,
                        [
                            new CreateBillerFieldRequestDto(
                                "customer_code",
                                "Customer Code",
                                "STRING",
                                "^[0-9]{6,12}$",
                                true,
                                1)
                        ])
                ]));

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal("GASCO", result.Data!.Code);
        var createdService = Assert.Single(result.Data.Services);
        var createdField = Assert.Single(createdService.Fields);
        Assert.Equal("customer_code", createdField.FieldKey);

        var audit = await db.AuditLogs.SingleAsync(a => a.Action == "BILLER_CREATED" && a.EntityId == result.Data.Id);
        Assert.Equal("ADMIN", audit.ActorType);
        Assert.Equal(adminId, audit.ActorUserId);
    }

    [Fact]
    public async Task CreateBillerAsync_RejectsDuplicateCode_AndInvalidRegex()
    {
        await using var db = CreateInMemoryDb();
        var adminId = await SeedAdminAsync(db);
        var service = new BillerCatalogService(db, new AuditLogService(db));

        var invalidRegex = await service.CreateBillerAsync(
            adminId,
            new CreateBillerRequestDto(
                "BADREGEX",
                "Bad Regex Biller",
                "REST_SYNC",
                "https://bad.example.local",
                10,
                null,
                true,
                [
                    new CreateBillerServiceRequestDto(
                        "SVC1",
                        "Service 1",
                        5m,
                        100m,
                        true,
                        [new CreateBillerFieldRequestDto("key", "Key", "STRING", "[unclosed", true, 1)])
                ]));

        Assert.False(invalidRegex.IsSuccess);
        Assert.Equal("INVALID_INPUT", invalidRegex.ErrorCode);

        var first = await service.CreateBillerAsync(
            adminId,
            new CreateBillerRequestDto("NETCO", "NetCo", "REST_SYNC", "https://netco.example.local"));
        Assert.True(first.IsSuccess);

        var duplicate = await service.CreateBillerAsync(
            adminId,
            new CreateBillerRequestDto("netco", "NetCo 2", "REST_SYNC", "https://netco2.example.local"));
        Assert.False(duplicate.IsSuccess);
        Assert.Equal("BILLER_CODE_EXISTS", duplicate.ErrorCode);
    }

    [Fact]
    public async Task DisableBillerAsync_ExcludesFromActiveCatalog_ButPreservesHistoricalLookup()
    {
        await using var db = CreateInMemoryDb();
        var adminId = await SeedAdminAsync(db);
        var service = new BillerCatalogService(db, new AuditLogService(db));

        var created = await service.CreateBillerAsync(
            adminId,
            new CreateBillerRequestDto(
                "TELCO",
                "TelCo",
                "REST_SYNC",
                "https://telco.example.local",
                10,
                null,
                true,
                [new CreateBillerServiceRequestDto("DSL", "DSL Bill", 20m, 2000m)]));

        var billerId = created.Data!.Id;
        var serviceId = created.Data.Services[0].Id;

        Assert.Single(await service.GetActiveBillersAsync());

        var disabled = await service.DisableBillerAsync(
            adminId,
            billerId,
            new DisableBillerRequestDto("Maintenance window"));

        Assert.True(disabled.IsSuccess, disabled.ErrorMessage);
        Assert.False(disabled.Data!.IsActive);
        Assert.Empty(await service.GetActiveBillersAsync());

        var activeServicesResult = await service.GetActiveServicesByBillerAsync(billerId);
        Assert.False(activeServicesResult.IsSuccess);
        Assert.Equal("BILLER_INACTIVE", activeServicesResult.ErrorCode);

        var historical = await service.GetServicesAsync([serviceId]);
        var historicalItem = Assert.Single(historical);
        Assert.False(historicalItem.IsActive);
        Assert.Equal("TELCO", historicalItem.BillerCode);

        Assert.Contains(db.AuditLogs, a => a.Action == "BILLER_DISABLED" && a.EntityId == billerId);
    }

    [Fact]
    public async Task PayLinkDbSeeder_SeedsElectroCoAquaCoTopUpNetIdempotently()
    {
        var dbName = $"seeder-test-{Guid.NewGuid():N}";
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddDbContext<PayLinkDbContext>(options =>
            options.UseInMemoryDatabase(dbName)
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));

        await using var provider = services.BuildServiceProvider();
        await PayLinkDbSeeder.SeedAsync(provider, includeDemoAccounts: false);
        await PayLinkDbSeeder.SeedAsync(provider, includeDemoAccounts: false);

        await using var verifyScope = provider.CreateAsyncScope();
        var db = verifyScope.ServiceProvider.GetRequiredService<PayLinkDbContext>();

        Assert.Equal(3, await db.Billers.CountAsync());
        Assert.Equal(3, await db.BillerServices.CountAsync());
        Assert.Equal(4, await db.BillerServiceFields.CountAsync());
        Assert.Equal(3, await db.FeeRules.CountAsync());
        Assert.True(await db.Billers.AnyAsync(b => b.Code == "ELECTROCO" && b.Protocol == "REST_SYNC"));
        Assert.True(await db.Billers.AnyAsync(b => b.Code == "AQUACO" && b.Protocol == "SOAP_XML"));
        Assert.True(await db.Billers.AnyAsync(b => b.Code == "TOPUPNET" && b.Protocol == "REST_ASYNC_CALLBACK"));
    }

    private static PayLinkDbContext CreateInMemoryDb()
    {
        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase($"biller-catalog-{Guid.NewGuid():N}")
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        return new PayLinkDbContext(options);
    }

    private static async Task<Guid> SeedAdminAsync(PayLinkDbContext db)
    {
        var adminId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        db.Users.Add(new User
        {
            Id = adminId,
            FullName = "Catalog Test Admin",
            Phone = "01099998888",
            Email = $"admin-{adminId:N}@test.local",
            PasswordHash = "hash",
            Status = "ACTIVE",
            CreatedAt = now,
            UpdatedAt = now
        });
        db.Admins.Add(new Admin
        {
            UserId = adminId,
            Department = "Catalog"
        });
        await db.SaveChangesAsync();
        return adminId;
    }
}
