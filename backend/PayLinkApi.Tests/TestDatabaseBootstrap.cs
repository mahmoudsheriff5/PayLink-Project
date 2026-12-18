using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;

namespace PayLinkApi.Tests;

internal static class TestDatabaseBootstrap
{
    private const string DefaultLocalTestConnection =
        "Server=localhost;Port=3306;Database=paylink_test;User=root;Password=rootpassword;";

    private static readonly object SyncLock = new();
    private static bool _initialized;

    [ModuleInitializer]
    internal static void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        lock (SyncLock)
        {
            if (_initialized)
            {
                return;
            }

            var connectionString = Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                connectionString = DefaultLocalTestConnection;
                Environment.SetEnvironmentVariable("PAYLINK_TEST_CONNECTION", connectionString);
            }

            try
            {
                var options = new DbContextOptionsBuilder<PayLinkDbContext>()
                    .UseMySql(connectionString, new MySqlServerVersion(new Version(8, 0, 0)))
                    .Options;

                using var db = new PayLinkDbContext(options);
                db.Database.Migrate();

                if (!db.Wallets.Any(w => w.WalletType == "PLATFORM"))
                {
                    db.Wallets.Add(new Wallet
                    {
                        Id = Guid.NewGuid(),
                        OwnerUserId = null,
                        WalletType = "PLATFORM",
                        Currency = "EGP",
                        AvailableBalance = 0m,
                        HeldBalance = 0m,
                        UpdatedAt = DateTime.UtcNow
                    });
                    db.SaveChanges();
                }
            }
            catch
            {
                // Allow non-DB unit tests to still execute if MySQL is not currently reachable;
                // DB-backed tests will surface the connection error directly.
            }

            _initialized = true;
        }
    }
}
