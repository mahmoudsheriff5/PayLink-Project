using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PayLink.Shared.DTOs;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.AccountsWallet.Services;
using PayLinkApi.Modules.BillerCatalog.Entities;
using PayLinkApi.Modules.BillerCatalog.Services;
using PayLinkApi.Modules.FeesCommissions.DTOs;
using PayLinkApi.Modules.FeesCommissions.Services;
using PayLinkApi.Modules.Notifications.Options;
using PayLinkApi.Modules.Notifications.Providers;
using PayLinkApi.Modules.Notifications.Services;
using PayLinkApi.Modules.PaymentProcessing.Entities;
using PayLinkApi.Modules.PaymentProcessing.Services;
using Xunit;

namespace PayLinkApi.Tests;

public sealed class DomainCoverageTests
{
    [Fact]
    public void JwtTokenService_CreatesCustomerAgentSupportAndAdminTokens_AndValidatesConfig()
    {
        var validSecret = Convert.ToBase64String(new byte[32]);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Secret"] = validSecret,
                ["Jwt:Issuer"] = "PayLinkApi",
                ["Jwt:Audience"] = "PayLinkClients",
                ["Jwt:ExpirationMinutes"] = "60"
            })
            .Build();

        var service = new JwtTokenService(config);
        var user = new User
        {
            Id = Guid.NewGuid(),
            FullName = "Coverage User",
            Email = "cov@test.local",
            Phone = "01000000001"
        };

        var customerToken = service.CreateToken(user, new Customer { UserId = user.Id, VerificationLevel = "VERIFIED" });
        var agentToken = service.CreateAgentToken(user, new Agent { UserId = user.Id, TerminalId = "TERM-1", CommissionRate = 0.4m });
        var supportToken = service.CreateSupportToken(user, new SupportEmployee { UserId = user.Id, SupportTier = "L2" });
        var adminToken = service.CreateAdminToken(user, new Admin { UserId = user.Id, Department = "Finance" });

        Assert.False(string.IsNullOrWhiteSpace(customerToken.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(agentToken.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(supportToken.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(adminToken.AccessToken));

        var badConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:Secret"] = "short" })
            .Build();
        Assert.Throws<InvalidOperationException>(() => new JwtTokenService(badConfig));
    }

    [Fact]
    public async Task FeeConfigurationService_UpdatesFeeRulesAndCreatesAndFetchesPromotions()
    {
        var options = CreateMySqlOptions();
        var suffix = Guid.NewGuid().ToString("N");
        var now = DateTime.UtcNow;
        var adminId = Guid.NewGuid();
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();

        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Users.Add(new User
            {
                Id = adminId,
                FullName = "Fee Admin",
                Phone = $"017{suffix[..8]}",
                Email = $"fee-admin-{suffix}@test.local",
                PasswordHash = "hash",
                Status = "ACTIVE",
                CreatedAt = now,
                UpdatedAt = now
            });
            setupDb.Admins.Add(new Admin { UserId = adminId, Department = "Pricing" });
            setupDb.Billers.Add(new Biller
            {
                Id = billerId,
                Code = $"FEE_{suffix[..6].ToUpperInvariant()}",
                Name = "Fee Test Biller",
                Protocol = "REST_SYNC",
                EndpointUrl = "http://mock-electroco:8080",
                TimeoutSeconds = 10,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            });
            setupDb.BillerServices.Add(new BillerService
            {
                Id = serviceId,
                BillerId = billerId,
                Code = $"FSVC_{suffix[..6].ToUpperInvariant()}",
                Name = "Electricity",
                MinAmount = 5m,
                MaxAmount = 10000m,
                IsActive = true,
                CreatedAt = now
            });
            await setupDb.SaveChangesAsync();
        }

        await using var db = new PayLinkDbContext(options);
        var audit = new AuditLogService(db);
        var catalog = new BillerCatalogService(db, audit);
        var feeConfig = new FeeConfigurationService(db, audit, catalog);

        // Fixed rule
        var fixedRes = await feeConfig.UpdateFeeRuleAsync(
            adminId,
            serviceId,
            new UpdateFeeRuleRequestDto { FeeType = "FIXED", FixedAmount = 2.50m });
        Assert.True(fixedRes.IsSuccess, fixedRes.ErrorMessage);

        // Percentage rule
        var pctRes = await feeConfig.UpdateFeeRuleAsync(
            adminId,
            serviceId,
            new UpdateFeeRuleRequestDto { FeeType = "PERCENTAGE", PercentageRate = 0.015m, MinFee = 1.00m });
        Assert.True(pctRes.IsSuccess, pctRes.ErrorMessage);

        // Tiered rule
        var tieredRes = await feeConfig.UpdateFeeRuleAsync(
            adminId,
            serviceId,
            new UpdateFeeRuleRequestDto { FeeType = "TIERED", TierThreshold = 200m, TierLowFee = 2m, TierHighFee = 4m });
        Assert.True(tieredRes.IsSuccess, tieredRes.ErrorMessage);

        // Invalid rule rejected
        var badRes = await feeConfig.UpdateFeeRuleAsync(
            adminId,
            serviceId,
            new UpdateFeeRuleRequestDto { FeeType = "UNKNOWN_TYPE" });
        Assert.False(badRes.IsSuccess);

        // Promotion create & fetch
        var promoRes = await feeConfig.CreatePromotionAsync(
            adminId,
            new CreatePromotionRequestDto
            {
                BillerId = billerId,
                Name = "Winter Zero Fee",
                StartsAt = DateTimeOffset.UtcNow.AddHours(-1),
                EndsAt = DateTimeOffset.UtcNow.AddDays(1),
                IsActive = true
            });
        Assert.True(promoRes.IsSuccess, promoRes.ErrorMessage);

        var fetchedPromo = await feeConfig.GetPromotionAsync(adminId, promoRes.Data!.Id);
        Assert.True(fetchedPromo.IsSuccess);
        Assert.Equal("Winter Zero Fee", fetchedPromo.Data!.Name);
    }

    [Fact]
    public async Task PaymentQueryService_ReturnsPaymentByReferenceAndDailyStats()
    {
        var options = CreateMySqlOptions();
        var suffix = Guid.NewGuid().ToString("N");
        var reportDate = new DateOnly(2026, 12, 16);
        var dayUtc = reportDate.ToDateTime(new TimeOnly(10, 0), DateTimeKind.Utc);
        var customerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var refCode = $"PAY-QRY-{suffix[..8].ToUpperInvariant()}";

        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Users.Add(new User
            {
                Id = customerId,
                FullName = "Query Customer",
                Phone = $"018{suffix[..8]}",
                Email = $"qry-{suffix}@test.local",
                PasswordHash = "hash",
                Status = "ACTIVE",
                CreatedAt = dayUtc,
                UpdatedAt = dayUtc
            });
            setupDb.Customers.Add(new Customer { UserId = customerId, VerificationLevel = "BASIC" });
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                OwnerUserId = customerId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 500m,
                HeldBalance = 0m,
                UpdatedAt = dayUtc
            });
            setupDb.Billers.Add(new Biller
            {
                Id = billerId,
                Code = $"QRY_{suffix[..6].ToUpperInvariant()}",
                Name = "Query Biller",
                Protocol = "REST_SYNC",
                EndpointUrl = "http://mock-electroco:8080",
                TimeoutSeconds = 10,
                IsActive = true,
                CreatedAt = dayUtc,
                UpdatedAt = dayUtc
            });
            setupDb.BillerServices.Add(new BillerService
            {
                Id = serviceId,
                BillerId = billerId,
                Code = $"QSVC_{suffix[..6].ToUpperInvariant()}",
                Name = "Water",
                MinAmount = 5m,
                MaxAmount = 10000m,
                IsActive = true,
                CreatedAt = dayUtc
            });
            setupDb.Payments.Add(new Payment
            {
                Id = paymentId,
                ReferenceCode = refCode,
                IdempotencyKey = $"idem-qry-{suffix}",
                RequestPayloadHash = suffix,
                CustomerId = customerId,
                WalletId = walletId,
                ServiceId = serviceId,
                BillAmount = 120m,
                FeeAmount = 2.5m,
                TotalAmount = 122.5m,
                CommissionAmount = 0m,
                Status = "COMPLETED",
                CreatedAt = dayUtc,
                UpdatedAt = dayUtc
            });
            setupDb.PaymentStatusHistory.Add(new PaymentStatusHistory
            {
                Id = Guid.NewGuid(),
                PaymentId = paymentId,
                FromStatus = "INITIATED",
                ToStatus = "COMPLETED",
                Reason = "Confirmed",
                ChangedAt = dayUtc
            });
            await setupDb.SaveChangesAsync();
        }

        await using var db = new PayLinkDbContext(options);
        var queryService = new PaymentQueryService(db, new BillerCatalogService(db, new AuditLogService(db)));

        var ownerResult = await queryService.GetByReferenceAsync(refCode, customerId, "CUSTOMER");
        Assert.True(ownerResult.IsSuccess);
        Assert.Single(ownerResult.Data!.StatusHistory);

        var supportResult = await queryService.GetByReferenceAsync(refCode, Guid.NewGuid(), "SUPPORT");
        Assert.True(supportResult.IsSuccess);

        var forbiddenResult = await queryService.GetByReferenceAsync(refCode, Guid.NewGuid(), "CUSTOMER");
        Assert.False(forbiddenResult.IsSuccess);
        Assert.Equal("FORBIDDEN", forbiddenResult.ErrorCode);

        var statsResult = await queryService.GetDailyStatsAsync(reportDate);
        Assert.True(statsResult.IsSuccess);
        Assert.NotNull(statsResult.Data);
    }

    [Fact]
    public async Task NotificationProvidersAndRefundNotification_WorkEndToEnd()
    {
        var okOpts = new SimpleOptionsMonitor<NotificationOptions>(new NotificationOptions());
        var failOpts = new SimpleOptionsMonitor<NotificationOptions>(new NotificationOptions
        {
            SimulateSmsFailure = true,
            SimulatePushFailure = true,
            SimulateEmailFailure = true
        });

        var smsOk = new MockSmsNotificationProvider(okOpts, NullLogger<MockSmsNotificationProvider>.Instance);
        var pushOk = new MockPushNotificationProvider(okOpts, NullLogger<MockPushNotificationProvider>.Instance);
        var emailOk = new MockEmailNotificationProvider(okOpts, NullLogger<MockEmailNotificationProvider>.Instance);

        Assert.True((await smsOk.SendAsync(Guid.NewGuid(), "010", "hello")).IsSuccess);
        Assert.True((await pushOk.SendAsync(Guid.NewGuid(), "u1", "hello")).IsSuccess);
        Assert.True((await emailOk.SendAsync(Guid.NewGuid(), "a@b.c", "hello")).IsSuccess);

        var smsFail = new MockSmsNotificationProvider(failOpts, NullLogger<MockSmsNotificationProvider>.Instance);
        var pushFail = new MockPushNotificationProvider(failOpts, NullLogger<MockPushNotificationProvider>.Instance);
        var emailFail = new MockEmailNotificationProvider(failOpts, NullLogger<MockEmailNotificationProvider>.Instance);

        Assert.False((await smsFail.SendAsync(Guid.NewGuid(), "010", "hello")).IsSuccess);
        Assert.False((await pushFail.SendAsync(Guid.NewGuid(), "u1", "hello")).IsSuccess);
        Assert.False((await emailFail.SendAsync(Guid.NewGuid(), "a@b.c", "hello")).IsSuccess);

        // Also test SendRefundCompletedAsync + GetUserNotificationsAsync
        var dbOpts = CreateMySqlOptions();
        var suffix = Guid.NewGuid().ToString("N");
        var now = DateTime.UtcNow;
        var customerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var refundId = Guid.NewGuid();

        await using (var setupDb = new PayLinkDbContext(dbOpts))
        {
            setupDb.Users.Add(new User
            {
                Id = customerId,
                FullName = "Refund Notif Customer",
                Phone = $"019{suffix[..8]}",
                Email = $"rnotif-{suffix}@test.local",
                PasswordHash = "hash",
                Status = "ACTIVE",
                CreatedAt = now,
                UpdatedAt = now
            });
            setupDb.Customers.Add(new Customer { UserId = customerId, VerificationLevel = "BASIC" });
            setupDb.Wallets.Add(new Wallet { Id = walletId, OwnerUserId = customerId, WalletType = "CUSTOMER", Currency = "EGP", AvailableBalance = 100m, HeldBalance = 0m, UpdatedAt = now });
            setupDb.Billers.Add(new Biller { Id = billerId, Code = $"RN_{suffix[..6].ToUpperInvariant()}", Name = "B", Protocol = "REST_SYNC", EndpointUrl = "http://mock:8080", TimeoutSeconds = 10, IsActive = true, CreatedAt = now, UpdatedAt = now });
            setupDb.BillerServices.Add(new BillerService { Id = serviceId, BillerId = billerId, Code = $"RS_{suffix[..6].ToUpperInvariant()}", Name = "S", MinAmount = 5m, MaxAmount = 1000m, IsActive = true, CreatedAt = now });
            setupDb.Payments.Add(new Payment { Id = paymentId, ReferenceCode = $"PAY-RN-{suffix[..6]}", IdempotencyKey = $"idem-rn-{suffix}", RequestPayloadHash = suffix, CustomerId = customerId, WalletId = walletId, ServiceId = serviceId, BillAmount = 50m, FeeAmount = 2.5m, TotalAmount = 52.5m, CommissionAmount = 0m, Status = "COMPLETED", CreatedAt = now, UpdatedAt = now });
            setupDb.RefundRequests.Add(new RefundRequest { Id = refundId, PaymentId = paymentId, RequestedByUserId = customerId, Reason = "Duplicate bill", Status = "COMPLETED", CreatedAt = now });
            await setupDb.SaveChangesAsync();
        }

        await using var db = new PayLinkDbContext(dbOpts);
        var notifService = new NotificationService(
            db,
            new INotificationChannelProvider[] { smsOk, pushOk, emailOk },
            new AuditLogService(db),
            okOpts,
            NullLogger<NotificationService>.Instance);

        var sent = await notifService.SendRefundCompletedAsync(
            new RefundCompletedEvent(refundId, paymentId, $"PAY-RN-{suffix[..6]}", customerId, 52.5m, DateTimeOffset.UtcNow));
        Assert.Equal(2, sent.Count);

        var myNotifications = await notifService.GetUserNotificationsAsync(customerId);
        Assert.Equal(2, myNotifications.Count);
    }

    private static DbContextOptions<PayLinkDbContext> CreateMySqlOptions()
    {
        var connectionString = Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(connectionString));
        return new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(connectionString!, new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;
    }

    private sealed class SimpleOptionsMonitor<T> : IOptionsMonitor<T>
    {
        public SimpleOptionsMonitor(T value) => CurrentValue = value;
        public T CurrentValue { get; }
        public T Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
