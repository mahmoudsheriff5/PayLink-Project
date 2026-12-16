
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.BillerCatalog.Entities;
using PayLinkApi.Modules.FeesCommissions.Entities;
using PayLinkApi.Modules.FraudChecks.Entities;

namespace PayLinkApi.Infrastructure;

// Seeds PayLink's default configurations, platform wallet, and development demo accounts.
public static class PayLinkDbSeeder
{
    private static readonly PasswordHasher<User> PasswordHasher = new();

    public static async Task SeedAsync(
        IServiceProvider services,
        bool includeDemoAccounts)
    {
        await using var scope = services.CreateAsyncScope();

        var db = scope.ServiceProvider.GetRequiredService<PayLinkDbContext>();

        // 1. Seed the default fraud and transaction limits.
        await EnsureLimitConfigAsync(db, "BASIC", 5000m);
        await EnsureLimitConfigAsync(db, "VERIFIED", 30000m);

        // 2. Create the system platform wallet.
        await EnsurePlatformWalletAsync(db);

        // 3. Seed the default biller catalog (ElectroCo, AquaCo, TopUpNet) and fee rules.
        var configuration = scope.ServiceProvider.GetService<IConfiguration>();
        await EnsureBillerCatalogAsync(db, configuration);

        // 4. Create demo accounts only in Development.
        if (includeDemoAccounts)
        {
            await EnsureDemoAccountsAsync(db);
        }

        await db.SaveChangesAsync();
    }

    private static async Task EnsureLimitConfigAsync(
        PayLinkDbContext db,
        string verificationLevel,
        decimal dailyLimit)
    {
        bool exists = await db.SystemLimitConfigs.AnyAsync(
            x => x.VerificationLevel == verificationLevel);

        if (exists)
            return;

        db.SystemLimitConfigs.Add(new SystemLimitConfig
        {
            VerificationLevel = verificationLevel,
            SingleTxMinEgp = 5m,
            SingleTxMaxEgp = 10000m,
            DailyLimitEgp = dailyLimit,
            VelocityMaxCount = 5,
            VelocityWindowSec = 60,
            VelocityBlockMin = 10,
            UpdatedAt = DateTime.UtcNow
        });
    }

    private static async Task EnsurePlatformWalletAsync(PayLinkDbContext db)
    {
        bool exists = await db.Wallets.AnyAsync(
            x => x.WalletType == "PLATFORM" && x.OwnerUserId == null);

        if (exists)
            return;

        db.Wallets.Add(new Wallet
        {
            OwnerUserId = null,
            WalletType = "PLATFORM",
            Currency = "EGP",
            AvailableBalance = 0m,
            HeldBalance = 0m,
            UpdatedAt = DateTime.UtcNow
        });
    }

    private static async Task EnsureDemoAccountsAsync(PayLinkDbContext db)
    {
        // BASIC customer.
        var basicCustomer = await GetOrCreateUserAsync(
            db,
            "Basic Demo Customer",
            "01000000001",
            "basic.customer@example.com",
            "Basic@PayLink123");

        if (!await db.Customers.AnyAsync(x => x.UserId == basicCustomer.Id))
        {
            db.Customers.Add(new Customer
            {
                UserId = basicCustomer.Id,
                VerificationLevel = "BASIC",
                User = basicCustomer
            });
        }

        await EnsureUserWalletAsync(db, basicCustomer, "CUSTOMER");

        // VERIFIED customer.
        var verifiedCustomer = await GetOrCreateUserAsync(
            db,
            "Verified Demo Customer",
            "01000000002",
            "verified.customer@example.com",
            "Verified@PayLink123");

        if (!await db.Customers.AnyAsync(x => x.UserId == verifiedCustomer.Id))
        {
            db.Customers.Add(new Customer
            {
                UserId = verifiedCustomer.Id,
                VerificationLevel = "VERIFIED",
                User = verifiedCustomer
            });
        }

        await EnsureUserWalletAsync(db, verifiedCustomer, "CUSTOMER");

        // Agent.
        var agent = await GetOrCreateUserAsync(
            db,
            "Demo Agent",
            "01000000003",
            "agent@example.com",
            "Agent@PayLink123");

        if (!await db.Agents.AnyAsync(x => x.UserId == agent.Id))
        {
            db.Agents.Add(new Agent
            {
                UserId = agent.Id,
                TerminalId = "TERM-DEMO-001",
                CommissionRate = 0.4000m,
                User = agent
            });
        }

        await EnsureUserWalletAsync(db, agent, "AGENT");

        // Admin.
        var admin = await GetOrCreateUserAsync(
            db,
            "Demo Admin",
            "01000000004",
            "admin@example.com",
            "Admin@PayLink123");

        if (!await db.Admins.AnyAsync(x => x.UserId == admin.Id))
        {
            db.Admins.Add(new Admin
            {
                UserId = admin.Id,
                Department = "Operations",
                User = admin
            });
        }

        // Support employee.
        var support = await GetOrCreateUserAsync(
            db,
            "Demo Support Employee",
            "01000000005",
            "support@example.com",
            "Support@PayLink123");

        if (!await db.SupportEmployees.AnyAsync(x => x.UserId == support.Id))
        {
            db.SupportEmployees.Add(new SupportEmployee
            {
                UserId = support.Id,
                SupportTier = "L1",
                User = support
            });
        }
    }

    private static async Task<User> GetOrCreateUserAsync(
        PayLinkDbContext db,
        string fullName,
        string phone,
        string email,
        string password)
    {
        var existingUser = await db.Users.SingleOrDefaultAsync(
            x => x.Email == email);

        if (existingUser != null)
            return existingUser;

        var user = new User
        {
            FullName = fullName,
            Phone = phone,
            Email = email,
            Status = "ACTIVE",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        user.PasswordHash = PasswordHasher.HashPassword(user, password);

        db.Users.Add(user);

        return user;
    }

    private static async Task EnsureUserWalletAsync(
        PayLinkDbContext db,
        User user,
        string walletType)
    {
        bool exists = await db.Wallets.AnyAsync(
            x => x.OwnerUserId == user.Id);

        if (exists)
            return;

        db.Wallets.Add(new Wallet
        {
            OwnerUserId = user.Id,
            WalletType = walletType,
            Currency = "EGP",
            AvailableBalance = 0m,
            HeldBalance = 0m,
            UpdatedAt = DateTime.UtcNow,
            OwnerUser = user
        });
    }

    private static async Task EnsureBillerCatalogAsync(
        PayLinkDbContext db,
        IConfiguration? configuration)
    {
        var now = DateTime.UtcNow;

        await EnsureBillerAsync(
            db,
            code: "ELECTROCO",
            name: "ElectroCo Electricity",
            protocol: "REST_SYNC",
            endpointUrl: configuration?["Billers:ElectroCo:BaseUrl"] ?? "http://mock-electroco:8081",
            timeoutSeconds: 10,
            adapterConfigJson: "{\"apiVersion\":\"v2\"}",
            serviceCode: "ELEC_BILL",
            serviceName: "Electricity Bill Payment",
            minAmount: 5m,
            maxAmount: 10000m,
            fields:
            [
                ("meter_number", "Meter Number", "STRING", "^[A-Za-z0-9-]{4,30}$", true, 1)
            ],
            feeType: "FIXED",
            fixedAmount: 2.50m,
            percentageRate: null,
            minFee: null,
            now: now);

        await EnsureBillerAsync(
            db,
            code: "AQUACO",
            name: "AquaCo Water",
            protocol: "SOAP_XML",
            endpointUrl: configuration?["Billers:AquaCo:BaseUrl"] ?? "http://mock-aquaco:8082",
            timeoutSeconds: 10,
            adapterConfigJson: "{}",
            serviceCode: "WATER_BILL",
            serviceName: "Water Bill Payment",
            minAmount: 5m,
            maxAmount: 10000m,
            fields:
            [
                ("account_number", "Water Account Number", "STRING", "^[A-Za-z0-9-]{4,30}$", true, 1)
            ],
            feeType: "FIXED",
            fixedAmount: 2.50m,
            percentageRate: null,
            minFee: null,
            now: now);

        await EnsureBillerAsync(
            db,
            code: "TOPUPNET",
            name: "TopUpNet Mobile",
            protocol: "REST_ASYNC_CALLBACK",
            endpointUrl: configuration?["Billers:TopUpNet:BaseUrl"] ?? "http://mock-topupnet:8083",
            timeoutSeconds: 10,
            adapterConfigJson: "{}",
            serviceCode: "MOBILE_TOPUP",
            serviceName: "Mobile Top-Up",
            minAmount: 5m,
            maxAmount: 5000m,
            fields:
            [
                ("phone_number", "Mobile Number", "STRING", "^01[0125][0-9]{8}$", true, 1),
                ("recharge_amount", "Top-Up Amount (EGP)", "NUMBER", "^[0-9]+(\\.[0-9]{1,2})?$", false, 2)
            ],
            feeType: "PERCENTAGE",
            fixedAmount: null,
            percentageRate: 0.0150m,
            minFee: 1.00m,
            now: now);
    }

    private static async Task EnsureBillerAsync(
        PayLinkDbContext db,
        string code,
        string name,
        string protocol,
        string endpointUrl,
        int timeoutSeconds,
        string adapterConfigJson,
        string serviceCode,
        string serviceName,
        decimal minAmount,
        decimal maxAmount,
        (string FieldKey, string DisplayLabel, string DataType, string? Regex, bool IsRequired, int DisplayOrder)[] fields,
        string feeType,
        decimal? fixedAmount,
        decimal? percentageRate,
        decimal? minFee,
        DateTime now)
    {
        var biller = await db.Billers
            .Include(b => b.Services)
            .SingleOrDefaultAsync(b => b.Code == code);

        if (biller == null)
        {
            biller = new Biller
            {
                Id = Guid.NewGuid(),
                Code = code,
                Name = name,
                Protocol = protocol,
                EndpointUrl = endpointUrl,
                TimeoutSeconds = timeoutSeconds,
                AdapterConfigJson = adapterConfigJson,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.Billers.Add(biller);
        }

        var service = biller.Services.SingleOrDefault(s => s.Code == serviceCode);
        if (service == null)
        {
            service = new BillerService
            {
                Id = Guid.NewGuid(),
                BillerId = biller.Id,
                Code = serviceCode,
                Name = serviceName,
                MinAmount = minAmount,
                MaxAmount = maxAmount,
                IsActive = true,
                CreatedAt = now
            };
            biller.Services.Add(service);
            db.BillerServices.Add(service);

            foreach (var field in fields)
            {
                var serviceField = new BillerServiceField
                {
                    Id = Guid.NewGuid(),
                    ServiceId = service.Id,
                    FieldKey = field.FieldKey,
                    DisplayLabel = field.DisplayLabel,
                    DataType = field.DataType,
                    ValidationRegex = field.Regex,
                    IsRequired = field.IsRequired,
                    DisplayOrder = field.DisplayOrder
                };
                service.Fields.Add(serviceField);
                db.BillerServiceFields.Add(serviceField);
            }
        }

        if (!await db.FeeRules.AnyAsync(r => r.ServiceId == service.Id))
        {
            db.FeeRules.Add(new FeeRule
            {
                Id = Guid.NewGuid(),
                ServiceId = service.Id,
                FeeType = feeType,
                FixedAmount = fixedAmount,
                PercentageRate = percentageRate,
                MinFee = minFee,
                IsActive = true,
                UpdatedAt = now
            });
        }
    }
}
