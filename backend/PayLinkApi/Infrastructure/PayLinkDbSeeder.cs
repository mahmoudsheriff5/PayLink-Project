
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PayLinkApi.Modules.AccountsWallet.Entities;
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

        // 3. Create demo accounts only in Development.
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
}
