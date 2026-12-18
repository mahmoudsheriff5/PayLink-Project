
using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.AccountsWallet.Services;
using PayLinkApi.Modules.PaymentProcessing.Entities;
using Pomelo.EntityFrameworkCore.MySql.Infrastructure;
using Xunit;

// Tests wallet operations against the separate MySQL test database.
public class WalletServiceTests
{
    [Fact]
    public async Task HoldFundsAsync_WithSufficientBalance_ReservesFundsAndCreatesLedgerEntries()
    {
        // Reads the connection string for the isolated test database.
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(
            string.IsNullOrWhiteSpace(connectionString),
            "PAYLINK_TEST_CONNECTION environment variable is missing.");

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var walletId = Guid.NewGuid();

        // Creates a test wallet with an initial balance of 1,000 EGP.
        var paymentId = Guid.NewGuid();
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 1000m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }
        await CreateTestPaymentAsync(options, paymentId, walletId);

        // Uses a fresh context to execute the actual wallet service.
        await using var db = new PayLinkDbContext(options);

        var service = new WalletService(db);
        var idempotencyKey = $"test-hold-{Guid.NewGuid():N}";

        var result = await service.HoldFundsAsync(
            walletId,
            300m,
            paymentId,
            idempotencyKey);

        // Verifies that the hold operation succeeded.
        Assert.True(result.IsSuccess, result.ErrorMessage);

        var updatedWallet = await db.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        // Verifies the wallet balances after reserving 300 EGP.
        Assert.Equal(700m, updatedWallet.AvailableBalance);
        Assert.Equal(300m, updatedWallet.HeldBalance);

        var entries = await db.LedgerEntries
            .AsNoTracking()
            .Where(e => e.WalletId == walletId)
            .ToListAsync();

        // Verifies that both sides of the hold were recorded.
        Assert.Equal(2, entries.Count);

        Assert.Contains(entries, e =>
            e.EntryType == "HOLD" &&
            e.BalanceBucket == "AVAILABLE" &&
            e.Amount == -300m);

        Assert.Contains(entries, e =>
            e.EntryType == "HOLD" &&
            e.BalanceBucket == "HELD" &&
            e.Amount == 300m);
    }

    [Fact]
    public async Task ReleaseHoldAsync_AfterHold_ReturnsFundsToAvailableBalance()
    {
        // Connects to the isolated MySQL test database.
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var walletId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();

        // Creates a wallet with 1,000 EGP.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 1000m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }
        await CreateTestPaymentAsync(options, paymentId, walletId);

        // Holds 300 EGP, then releases the same payment.
        await using var db = new PayLinkDbContext(options);
        var service = new WalletService(db);

        var holdResult = await service.HoldFundsAsync(
            walletId, 300m, paymentId, $"release-test-{Guid.NewGuid():N}");

        Assert.True(holdResult.IsSuccess, holdResult.ErrorMessage);

        var releaseResult = await service.ReleaseHoldAsync(paymentId);

        Assert.True(releaseResult.IsSuccess, releaseResult.ErrorMessage);

        // Checks that the released money returns to available balance.
        var wallet = await db.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(1000m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);

        // Checks that both release ledger entries exist.
        var releaseEntries = await db.LedgerEntries
            .AsNoTracking()
            .Where(e => e.WalletId == walletId &&
                        e.EntryType == "RELEASE_HOLD")
            .ToListAsync();

        Assert.Equal(2, releaseEntries.Count);
    }

    [Fact]
    public async Task SettleHoldAsync_AfterHold_CapturesReservedFunds()
    {
        // Connects to the isolated MySQL test database.
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var walletId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();

        // Creates a wallet with 1,000 EGP.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 1000m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }
        await CreateTestPaymentAsync(options, paymentId, walletId);

        // Holds 300 EGP, then captures the reserved amount.
        await using var db = new PayLinkDbContext(options);
        var service = new WalletService(db);

        var holdResult = await service.HoldFundsAsync(
            walletId, 300m, paymentId, $"capture-test-{Guid.NewGuid():N}");

        Assert.True(holdResult.IsSuccess, holdResult.ErrorMessage);

        var captureResult = await service.SettleHoldAsync(paymentId);

        Assert.True(captureResult.IsSuccess, captureResult.ErrorMessage);

        // Checks that captured funds are removed from the held balance.
        var wallet = await db.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(700m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);

        // Checks that the capture was recorded in the ledger.
        var captureEntry = await db.LedgerEntries
            .AsNoTracking()
            .SingleAsync(e =>
                e.WalletId == walletId &&
                e.EntryType == "CAPTURE");

        Assert.Equal("HELD", captureEntry.BalanceBucket);
        Assert.Equal(-300m, captureEntry.Amount);
    }

    [Fact]
    public async Task HoldFundsAsync_WithInsufficientBalance_RejectsRequestWithoutChangingWallet()
    {
        // Connects to the isolated MySQL test database.
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var walletId = Guid.NewGuid();

        // Creates a wallet containing only 200 EGP.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 200m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }

        // Attempts to hold 300 EGP from the wallet.
        await using var db = new PayLinkDbContext(options);
        var service = new WalletService(db);

        var result = await service.HoldFundsAsync(
            walletId,
            300m,
            Guid.NewGuid(),
            $"insufficient-test-{Guid.NewGuid():N}");

        // Confirms that the request was rejected.
        Assert.False(result.IsSuccess);

        // Confirms that the wallet balances remain unchanged.
        var wallet = await db.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(200m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);

        // Confirms that no financial ledger entries were created.
        var ledgerCount = await db.LedgerEntries
            .CountAsync(e => e.WalletId == walletId);

        Assert.Equal(0, ledgerCount);
    }

    [Fact]
    public async Task HoldFundsAsync_DuplicateRequest_DoesNotReserveFundsTwice()
    {
        // Connects to the isolated MySQL test database.
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var walletId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var idempotencyKey = $"duplicate-hold-{Guid.NewGuid():N}";

        // Creates a wallet containing 1,000 EGP.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 1000m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }
        await CreateTestPaymentAsync(options, paymentId, walletId);

        // Sends the original hold request.
        await using (var firstDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(firstDb);

            var firstResult = await service.HoldFundsAsync(
                walletId, 300m, paymentId, idempotencyKey);

            Assert.True(firstResult.IsSuccess, firstResult.ErrorMessage);
        }

        // Simulates retrying the exact same request using a fresh context.
        await using (var secondDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(secondDb);

            var secondResult = await service.HoldFundsAsync(
                walletId, 300m, paymentId, idempotencyKey);

            Assert.True(secondResult.IsSuccess, secondResult.ErrorMessage);
        }

        // Verifies that the wallet was changed only once.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(700m, wallet.AvailableBalance);
        Assert.Equal(300m, wallet.HeldBalance);

        // Verifies that only the original two ledger entries exist.
        var ledgerCount = await verificationDb.LedgerEntries
            .CountAsync(e => e.WalletId == walletId);

        Assert.Equal(2, ledgerCount);
    }

    [Fact]
    public async Task HoldFundsAsync_ConcurrentRequests_OnlyOneHoldSucceeds()
    {
        // Connects to the isolated MySQL test database.
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var walletId = Guid.NewGuid();

        // Creates a wallet containing 400 EGP.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 400m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }

        // Makes both hold requests start together.
        var startGate = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        // Each request uses its own database context.
        async Task<bool> AttemptHoldAsync(Guid paymentId, string idempotencyKey)
        {
            await startGate.Task;

            await using var db = new PayLinkDbContext(options);
            var service = new WalletService(db);

            var result = await service.HoldFundsAsync(
                walletId,
                300m,
                paymentId,
                idempotencyKey);

            return result.IsSuccess;
        }

        // Prepares two independent requests for the same wallet.
        var firstPaymentId = Guid.NewGuid();
        var secondPaymentId = Guid.NewGuid();
        await CreateTestPaymentAsync(options, firstPaymentId, walletId);
        await CreateTestPaymentAsync(options, secondPaymentId, walletId);

        var firstTask = AttemptHoldAsync(
            firstPaymentId,
            $"concurrent-hold-1-{Guid.NewGuid():N}");

        var secondTask = AttemptHoldAsync(
            secondPaymentId,
            $"concurrent-hold-2-{Guid.NewGuid():N}");

        // Releases both requests to execute concurrently.
        startGate.SetResult(true);

        var results = await Task.WhenAll(firstTask, secondTask);

        // Exactly one request must succeed and the other must fail.
        Assert.Equal(1, results.Count(success => success));
        Assert.Equal(1, results.Count(success => !success));

        // Reads the final wallet state using a fresh context.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        // Confirms that the wallet never became overdrawn.
        Assert.Equal(100m, wallet.AvailableBalance);
        Assert.Equal(300m, wallet.HeldBalance);

        // Confirms that only the successful hold created ledger entries.
        var entries = await verificationDb.LedgerEntries
            .AsNoTracking()
            .Where(e => e.WalletId == walletId)
            .ToListAsync();

        Assert.Equal(2, entries.Count);

        Assert.Contains(entries, e =>
            e.EntryType == "HOLD" &&
            e.BalanceBucket == "AVAILABLE" &&
            e.Amount == -300m);

        Assert.Contains(entries, e =>
            e.EntryType == "HOLD" &&
            e.BalanceBucket == "HELD" &&
            e.Amount == 300m);
    }

    [Fact]
    public async Task ReleaseHoldAsync_DuplicateRequest_DoesNotReleaseFundsTwice()
    {
        // Connects to the isolated MySQL test database.
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var walletId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();

        // Creates a wallet containing 1,000 EGP.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 1000m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }
        await CreateTestPaymentAsync(options, paymentId, walletId);

        // Reserves 300 EGP for the payment.
        await using (var holdDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(holdDb);

            var holdResult = await service.HoldFundsAsync(
                walletId,
                300m,
                paymentId,
                $"duplicate-release-{Guid.NewGuid():N}");

            Assert.True(holdResult.IsSuccess, holdResult.ErrorMessage);
        }

        // Releases the hold for the first time.
        await using (var firstReleaseDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(firstReleaseDb);

            var result = await service.ReleaseHoldAsync(paymentId);

            Assert.True(result.IsSuccess, result.ErrorMessage);
        }

        // Retries the same release using a fresh database context.
        await using (var secondReleaseDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(secondReleaseDb);

            var result = await service.ReleaseHoldAsync(paymentId);

            Assert.True(result.IsSuccess, result.ErrorMessage);
        }

        // Verifies that the wallet was credited only once.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(1000m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);

        // Verifies that only two release entries were created.
        var releaseEntries = await verificationDb.LedgerEntries
            .AsNoTracking()
            .Where(e =>
                e.WalletId == walletId &&
                e.EntryType == "RELEASE_HOLD")
            .ToListAsync();

        Assert.Equal(2, releaseEntries.Count);

        // Verifies that the original hold and release remain the only entries.
        var totalEntries = await verificationDb.LedgerEntries
            .CountAsync(e => e.WalletId == walletId);

        Assert.Equal(4, totalEntries);
    }

    [Fact]
    public async Task ReleaseHoldAsync_AfterCapture_RejectsRelease()
    {
        // Connects to the isolated MySQL test database.
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var walletId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();

        // Creates a wallet containing 1,000 EGP.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 1000m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }
        await CreateTestPaymentAsync(options, paymentId, walletId);

        // Reserves 300 EGP for the payment.
        await using (var holdDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(holdDb);

            var result = await service.HoldFundsAsync(
                walletId,
                300m,
                paymentId,
                $"release-after-capture-{Guid.NewGuid():N}");

            Assert.True(result.IsSuccess, result.ErrorMessage);
        }

        // Captures the reserved 300 EGP.
        await using (var captureDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(captureDb);

            var result = await service.SettleHoldAsync(paymentId);

            Assert.True(result.IsSuccess, result.ErrorMessage);
        }

        // Attempts to release the already captured payment.
        await using (var releaseDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(releaseDb);

            var result = await service.ReleaseHoldAsync(paymentId);

            Assert.False(result.IsSuccess);
        }

        // Verifies that the wallet balances were not changed by the rejected release.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(700m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);

        // Confirms that capture exists and no release entries were created.
        var entries = await verificationDb.LedgerEntries
            .AsNoTracking()
            .Where(e => e.WalletId == walletId)
            .ToListAsync();

        Assert.Equal(3, entries.Count);
        Assert.Single(entries, e => e.EntryType == "CAPTURE");
        Assert.DoesNotContain(entries, e => e.EntryType == "RELEASE_HOLD");
    }

    [Fact]
    public async Task SettleHoldAsync_AfterRelease_RejectsCapture()
    {
        // Connects to the isolated MySQL test database.
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var walletId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();

        // Creates a wallet containing 1,000 EGP.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 1000m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }
        await CreateTestPaymentAsync(options, paymentId, walletId);

        // Reserves 300 EGP for the payment.
        await using (var holdDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(holdDb);

            var result = await service.HoldFundsAsync(
                walletId,
                300m,
                paymentId,
                $"capture-after-release-{Guid.NewGuid():N}");

            Assert.True(result.IsSuccess, result.ErrorMessage);
        }

        // Releases the reserved 300 EGP.
        await using (var releaseDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(releaseDb);

            var result = await service.ReleaseHoldAsync(paymentId);

            Assert.True(result.IsSuccess, result.ErrorMessage);
        }

        // Attempts to capture a payment whose hold was already released.
        await using (var captureDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(captureDb);

            var result = await service.SettleHoldAsync(paymentId);

            Assert.False(result.IsSuccess);
        }

        // Verifies that the rejected capture did not change wallet balances.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(1000m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);

        // Verifies that the hold and release entries exist, but no capture exists.
        var entries = await verificationDb.LedgerEntries
            .AsNoTracking()
            .Where(e => e.WalletId == walletId)
            .ToListAsync();

        Assert.Equal(4, entries.Count);

        Assert.DoesNotContain(
            entries,
            e => e.EntryType == "CAPTURE");
    }

    [Fact]
    public async Task SettleHoldAsync_DuplicateRequest_DoesNotCaptureFundsTwice()
    {
        // Connects to the isolated MySQL test database.
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var walletId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();

        // Creates a wallet containing 1,000 EGP.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 1000m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }
        await CreateTestPaymentAsync(options, paymentId, walletId);

        // Reserves 300 EGP for the payment.
        await using (var holdDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(holdDb);

            var result = await service.HoldFundsAsync(
                walletId,
                300m,
                paymentId,
                $"duplicate-capture-{Guid.NewGuid():N}");

            Assert.True(result.IsSuccess, result.ErrorMessage);
        }

        // Captures the reserved amount for the first time.
        await using (var firstCaptureDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(firstCaptureDb);

            var result = await service.SettleHoldAsync(paymentId);

            Assert.True(result.IsSuccess, result.ErrorMessage);
        }

        // Retries the same capture using a fresh database context.
        await using (var secondCaptureDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(secondCaptureDb);

            var result = await service.SettleHoldAsync(paymentId);

            Assert.True(result.IsSuccess, result.ErrorMessage);
        }

        // Verifies that the wallet was captured only once.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(700m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);

        // Verifies that exactly one capture entry exists.
        var captureEntries = await verificationDb.LedgerEntries
            .AsNoTracking()
            .Where(e =>
                e.WalletId == walletId &&
                e.EntryType == "CAPTURE")
            .ToListAsync();

        Assert.Single(captureEntries);
        Assert.Equal(-300m, captureEntries[0].Amount);

        // Verifies that the hold and capture created only three ledger entries.
        var totalEntries = await verificationDb.LedgerEntries
            .CountAsync(e => e.WalletId == walletId);

        Assert.Equal(3, totalEntries);
    }

    [Fact]
    public async Task HoldFundsAsync_ReusedKeyForDifferentPayment_ReturnsIdempotencyConflict()
    {
        // Connects to the isolated MySQL test database.
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var walletId = Guid.NewGuid();
        var firstPaymentId = Guid.NewGuid();
        var secondPaymentId = Guid.NewGuid();
        var idempotencyKey = $"conflict-test-{Guid.NewGuid():N}";

        // Creates a wallet containing 1,000 EGP.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 1000m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }
        await CreateTestPaymentAsync(options, firstPaymentId, walletId);
        await CreateTestPaymentAsync(options, secondPaymentId, walletId);

        // Executes the original hold request.
        await using (var firstDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(firstDb);

            var result = await service.HoldFundsAsync(
                walletId,
                300m,
                firstPaymentId,
                idempotencyKey);

            Assert.True(result.IsSuccess, result.ErrorMessage);
        }

        // Reuses the same key for a different payment.
        await using (var secondDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(secondDb);

            var result = await service.HoldFundsAsync(
                walletId,
                300m,
                secondPaymentId,
                idempotencyKey);

            // The service must reject the conflicting request.
            Assert.False(result.IsSuccess);
            Assert.Equal("IDEMPOTENCY_CONFLICT", result.ErrorCode);
        }

        // Verifies that only the original request changed the wallet.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(700m, wallet.AvailableBalance);
        Assert.Equal(300m, wallet.HeldBalance);

        // Verifies that no additional ledger entries were created.
        var entries = await verificationDb.LedgerEntries
            .AsNoTracking()
            .Where(e => e.WalletId == walletId)
            .ToListAsync();

        Assert.Equal(2, entries.Count);
    }

    [Fact]
    public async Task CreditFeeIncomeAsync_ValidFee_CreditsPlatformWallet()
    {
        // Connects to the isolated MySQL test database.
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var paymentId = Guid.NewGuid();
        var feeAmount = 25m;
        Guid platformWalletId;
        decimal initialBalance;

        // Finds the platform wallet or creates one for this test.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            var platformWallet = await setupDb.Wallets
                .FirstOrDefaultAsync(w => w.WalletType == "PLATFORM");

            if (platformWallet == null)
            {
                platformWallet = new Wallet
                {
                    Id = Guid.NewGuid(),
                    WalletType = "PLATFORM",
                    Currency = "EGP",
                    AvailableBalance = 0m,
                    HeldBalance = 0m,
                    UpdatedAt = DateTime.UtcNow
                };

                setupDb.Wallets.Add(platformWallet);
                await setupDb.SaveChangesAsync();
            }

            platformWalletId = platformWallet.Id;
            initialBalance = platformWallet.AvailableBalance;
        }
        await CreateTestPaymentAsync(options, paymentId);

        // Credits the platform with the payment fee.
        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletService(db);

            var result = await service.CreditFeeIncomeAsync(
                paymentId,
                feeAmount);

            Assert.True(result.IsSuccess, result.ErrorMessage);
        }

        // Verifies that the platform balance increased by the fee.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == platformWalletId);

        Assert.Equal(initialBalance + feeAmount, wallet.AvailableBalance);

        // Verifies that the fee was recorded in the financial ledger.
        var feeEntry = await verificationDb.LedgerEntries
            .AsNoTracking()
            .SingleAsync(e =>
                e.PaymentId == paymentId &&
                e.EntryType == "FEE_INCOME");

        Assert.Equal(platformWalletId, feeEntry.WalletId);
        Assert.Equal("AVAILABLE", feeEntry.BalanceBucket);
        Assert.Equal(feeAmount, feeEntry.Amount);

        // Confirms that the fee credit was audited.
        Assert.True(await verificationDb.AuditLogs
            .AnyAsync(a =>
                a.EntityId == paymentId &&
                a.Action == "FEE_CREDITED"));
    }

    [Fact]
    public async Task CreditFeeIncomeAsync_DuplicateRequest_DoesNotCreditTwice()
    {
        // Connects to the isolated MySQL test database.
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var paymentId = Guid.NewGuid();
        var feeAmount = 25m;
        Guid platformWalletId;
        decimal initialBalance;

        // Finds the platform wallet and records its initial balance.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            var platformWallet = await setupDb.Wallets
                .OrderBy(w => w.Id)
                .FirstAsync(w => w.WalletType == "PLATFORM");

            platformWalletId = platformWallet.Id;
            initialBalance = platformWallet.AvailableBalance;
        }
        await CreateTestPaymentAsync(options, paymentId);

        // Sends the original fee credit request.
        await using (var firstDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(firstDb);

            var result = await service.CreditFeeIncomeAsync(
                paymentId,
                feeAmount);

            Assert.True(result.IsSuccess, result.ErrorMessage);
        }

        // Retries the same request using a fresh database context.
        await using (var secondDb = new PayLinkDbContext(options))
        {
            var service = new WalletService(secondDb);

            var result = await service.CreditFeeIncomeAsync(
                paymentId,
                feeAmount);

            Assert.True(result.IsSuccess, result.ErrorMessage);
        }

        // Verifies that the platform received the fee only once.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == platformWalletId);

        Assert.Equal(initialBalance + feeAmount, wallet.AvailableBalance);

        // Verifies that exactly one fee ledger entry exists.
        var feeEntries = await verificationDb.LedgerEntries
            .Where(e =>
                e.PaymentId == paymentId &&
                e.EntryType == "FEE_INCOME")
            .ToListAsync();

        Assert.Single(feeEntries);

        // Verifies that the operation was audited only once.
        var auditCount = await verificationDb.AuditLogs
            .CountAsync(a =>
                a.EntityId == paymentId &&
                a.Action == "FEE_CREDITED");

        Assert.Equal(1, auditCount);
    }

    [Fact]
    public async Task CreditAgentCommissionAsync_ValidCommission_CreditsAgentWallet()
    {
        // Connects to the isolated MySQL test database.
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var walletId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var commissionAmount = 15m;

        // Creates an agent wallet with an initial balance of 100 EGP.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                WalletType = "AGENT",
                Currency = "EGP",
                AvailableBalance = 100m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }
        await CreateTestPaymentAsync(options, paymentId);

        // Credits the agent with the commission.
        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletService(db);

            var result = await service.CreditAgentCommissionAsync(
                walletId,
                paymentId,
                commissionAmount);

            Assert.True(result.IsSuccess, result.ErrorMessage);
        }

        // Verifies that the agent's balance increased by 15 EGP.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(115m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);

        // Verifies that the commission was recorded in the ledger.
        var commissionEntry = await verificationDb.LedgerEntries
            .AsNoTracking()
            .SingleAsync(e =>
                e.PaymentId == paymentId &&
                e.EntryType == "AGENT_COMMISSION");

        Assert.Equal(walletId, commissionEntry.WalletId);
        Assert.Equal("AVAILABLE", commissionEntry.BalanceBucket);
        Assert.Equal(commissionAmount, commissionEntry.Amount);

        // Confirms that the commission credit was audited.
        Assert.True(await verificationDb.AuditLogs
            .AnyAsync(a =>
                a.EntityId == paymentId &&
                a.Action == "AGENT_COMMISSION_CREDITED"));
    }

    [Fact]
    public async Task CreditAgentCommissionAsync_DuplicateRequest_DoesNotCreditTwice()
    {
        // Connects to the isolated MySQL test database.
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var walletId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();

        // Creates an agent wallet with an initial balance of 100 EGP.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                WalletType = "AGENT",
                Currency = "EGP",
                AvailableBalance = 100m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }
        await CreateTestPaymentAsync(options, paymentId);

        // Submits the same commission request twice.
        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletService(db);

            var firstResult = await service.CreditAgentCommissionAsync(
                walletId, paymentId, 15m);

            Assert.True(firstResult.IsSuccess, firstResult.ErrorMessage);
        }

        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletService(db);

            var secondResult = await service.CreditAgentCommissionAsync(
                walletId, paymentId, 15m);

            Assert.True(secondResult.IsSuccess, secondResult.ErrorMessage);
        }

        // Verifies that the commission was credited only once.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(115m, wallet.AvailableBalance);

        // Verifies that only one commission ledger entry exists.
        var entries = await verificationDb.LedgerEntries
            .Where(e =>
                e.PaymentId == paymentId &&
                e.EntryType == "AGENT_COMMISSION")
            .ToListAsync();

        Assert.Single(entries);

        // Verifies that only one commission audit record exists.
        var auditCount = await verificationDb.AuditLogs
            .CountAsync(a =>
                a.EntityId == paymentId &&
                a.Action == "AGENT_COMMISSION_CREDITED");

        Assert.Equal(1, auditCount);
    }

    [Fact]
    public async Task CreditAgentCommissionAsync_NonAgentWallet_RejectsRequest()
    {
        // Connects to the isolated MySQL test database.
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var walletId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();

        // Creates a CUSTOMER wallet instead of an AGENT wallet.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 100m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }

        // Attempts to credit an agent commission to the customer wallet.
        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletService(db);

            var result = await service.CreditAgentCommissionAsync(
                walletId,
                paymentId,
                15m);

            Assert.False(result.IsSuccess);
        }

        // Verifies that the rejected request changed nothing.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(100m, wallet.AvailableBalance);

        // Confirms that no commission ledger entry was created.
        var entries = await verificationDb.LedgerEntries
            .Where(e =>
                e.PaymentId == paymentId &&
                e.EntryType == "AGENT_COMMISSION")
            .ToListAsync();

        Assert.Empty(entries);
    }

    [Fact]
    public async Task CreditAgentCommissionAsync_ReusedKeyWithDifferentAmount_ReturnsConflict()
    {
        // Connects to the isolated MySQL test database.
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var walletId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();

        // Creates an agent wallet with an initial balance of 100 EGP.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                WalletType = "AGENT",
                Currency = "EGP",
                AvailableBalance = 100m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }
        await CreateTestPaymentAsync(options, paymentId);

        // First request credits a commission of 15 EGP.
        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletService(db);

            var firstResult = await service.CreditAgentCommissionAsync(
                walletId, paymentId, 15m);

            Assert.True(firstResult.IsSuccess, firstResult.ErrorMessage);
        }

        // Reuses the same payment and wallet but changes the amount to 20 EGP.
        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletService(db);

            var secondResult = await service.CreditAgentCommissionAsync(
                walletId, paymentId, 20m);

            Assert.False(secondResult.IsSuccess);
        }

        // Verifies that the original commission remains the only credit.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(115m, wallet.AvailableBalance);

        // Confirms that only the original 15 EGP commission was recorded.
        var entries = await verificationDb.LedgerEntries
            .Where(e =>
                e.PaymentId == paymentId &&
                e.EntryType == "AGENT_COMMISSION")
            .ToListAsync();

        Assert.Single(entries);
        Assert.Equal(15m, entries[0].Amount);

        // Confirms that only one commission audit record exists.
        var auditCount = await verificationDb.AuditLogs
            .CountAsync(a =>
                a.EntityId == paymentId &&
                a.Action == "AGENT_COMMISSION_CREDITED");

        Assert.Equal(1, auditCount);
    }


    [Fact]
    public async Task WithdrawFundsAsync_WithSufficientBalance_DebitsWalletAndWritesLedgerAndAudit()
    {
        var options = CreateMySqlOptions();
        var walletId = await CreateWalletAsync(options, 1000m);
        var key = $"withdraw-{Guid.NewGuid():N}";

        await using (var db = new PayLinkDbContext(options))
        {
            var result = await new WalletService(db).WithdrawFundsAsync(walletId, 250m, key);
            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.NotEqual(Guid.Empty, result.Data);
        }

        await using var verifyDb = new PayLinkDbContext(options);
        var wallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.Id == walletId);
        Assert.Equal(750m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);

        var entry = await verifyDb.LedgerEntries.AsNoTracking().SingleAsync(e => e.IdempotencyKey == key);
        Assert.Equal("WITHDRAWAL", entry.EntryType);
        Assert.Equal("AVAILABLE", entry.BalanceBucket);
        Assert.Equal(-250m, entry.Amount);
        Assert.Equal(walletId, entry.WalletId);

        Assert.True(await verifyDb.AuditLogs.AnyAsync(a =>
            a.Action == "FUNDS_WITHDRAWN" && a.EntityType == "WALLET" && a.EntityId == walletId));
    }

    [Fact]
    public async Task WithdrawFundsAsync_InsufficientBalance_DoesNotChangeWalletOrWriteLedger()
    {
        var options = CreateMySqlOptions();
        var walletId = await CreateWalletAsync(options, 100m);
        var key = $"withdraw-insufficient-{Guid.NewGuid():N}";

        await using (var db = new PayLinkDbContext(options))
        {
            var result = await new WalletService(db).WithdrawFundsAsync(walletId, 150m, key);
            Assert.False(result.IsSuccess);
            Assert.Equal("INSUFFICIENT_FUNDS", result.ErrorCode);
        }

        await using var verifyDb = new PayLinkDbContext(options);
        var wallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.Id == walletId);
        Assert.Equal(100m, wallet.AvailableBalance);
        Assert.False(await verifyDb.LedgerEntries.AnyAsync(e => e.IdempotencyKey == key));
    }

    [Fact]
    public async Task WithdrawFundsAsync_DuplicateRequest_DoesNotDebitTwice()
    {
        var options = CreateMySqlOptions();
        var walletId = await CreateWalletAsync(options, 500m);
        var key = $"withdraw-duplicate-{Guid.NewGuid():N}";
        Guid firstId;

        await using (var db = new PayLinkDbContext(options))
        {
            var first = await new WalletService(db).WithdrawFundsAsync(walletId, 125m, key);
            Assert.True(first.IsSuccess, first.ErrorMessage);
            firstId = first.Data;
        }

        await using (var db = new PayLinkDbContext(options))
        {
            var retry = await new WalletService(db).WithdrawFundsAsync(walletId, 125m, key);
            Assert.True(retry.IsSuccess, retry.ErrorMessage);
            Assert.Equal(firstId, retry.Data);
        }

        await using var verifyDb = new PayLinkDbContext(options);
        var wallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.Id == walletId);
        Assert.Equal(375m, wallet.AvailableBalance);
        Assert.Equal(1, await verifyDb.LedgerEntries.CountAsync(e => e.IdempotencyKey == key));
        Assert.Equal(1, await verifyDb.AuditLogs.CountAsync(a => a.Action == "FUNDS_WITHDRAWN" && a.EntityId == walletId));
    }

    [Fact]
    public async Task WithdrawFundsAsync_ReusedKeyWithDifferentRequest_ReturnsConflict()
    {
        var options = CreateMySqlOptions();
        var walletId = await CreateWalletAsync(options, 500m);
        var key = $"withdraw-conflict-{Guid.NewGuid():N}";

        await using (var db = new PayLinkDbContext(options))
        {
            Assert.True((await new WalletService(db).WithdrawFundsAsync(walletId, 100m, key)).IsSuccess);
        }

        await using (var db = new PayLinkDbContext(options))
        {
            var result = await new WalletService(db).WithdrawFundsAsync(walletId, 90m, key);
            Assert.False(result.IsSuccess);
            Assert.Equal("IDEMPOTENCY_CONFLICT", result.ErrorCode);
        }
    }

    [Fact]
    public async Task WithdrawFundsAsync_ConcurrentRequests_OnlyOneWithdrawalSucceeds()
    {
        var options = CreateMySqlOptions();
        var walletId = await CreateWalletAsync(options, 400m);
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<bool> WithdrawAsync(string key)
        {
            await gate.Task;
            await using var db = new PayLinkDbContext(options);
            var result = await new WalletService(db).WithdrawFundsAsync(walletId, 300m, key);
            return result.IsSuccess;
        }

        var first = WithdrawAsync($"withdraw-concurrent-a-{Guid.NewGuid():N}");
        var second = WithdrawAsync($"withdraw-concurrent-b-{Guid.NewGuid():N}");
        gate.SetResult(true);
        var results = await Task.WhenAll(first, second);

        Assert.Equal(1, results.Count(x => x));
        Assert.Equal(1, results.Count(x => !x));

        await using var verifyDb = new PayLinkDbContext(options);
        var wallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.Id == walletId);
        Assert.Equal(100m, wallet.AvailableBalance);
        Assert.Equal(1, await verifyDb.LedgerEntries.CountAsync(e => e.WalletId == walletId && e.EntryType == "WITHDRAWAL"));
    }

    private static DbContextOptions<PayLinkDbContext> CreateMySqlOptions()
    {
        var connectionString = Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(connectionString),
            "PAYLINK_TEST_CONNECTION environment variable is missing.");
        return new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(connectionString!, new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;
    }

    private static async Task<Guid> CreateWalletAsync(
        DbContextOptions<PayLinkDbContext> options,
        decimal openingBalance)
    {
        var walletId = Guid.NewGuid();
        await using var db = new PayLinkDbContext(options);
        db.Wallets.Add(new Wallet
        {
            Id = walletId,
            WalletType = "CUSTOMER",
            Currency = "EGP",
            AvailableBalance = openingBalance,
            HeldBalance = 0m,
            UpdatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return walletId;
    }

    private static async Task CreateTestPaymentAsync(
        DbContextOptions<PayLinkDbContext> options,
        Guid paymentId,
        Guid? customerWalletId = null,
        decimal amount = 300m)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var customerId = Guid.NewGuid();
        var walletId = customerWalletId ?? Guid.NewGuid();
        var now = DateTime.UtcNow;

        await using var db = new PayLinkDbContext(options);

        db.Users.Add(new User
        {
            Id = customerId,
            FullName = "Ledger Test Customer",
            Phone = $"010{suffix[..8]}",
            Email = $"ledger-test-{suffix}@test.local",
            PasswordHash = "test-hash",
            Status = "ACTIVE",
            CreatedAt = now,
            UpdatedAt = now
        });

        db.Customers.Add(new Customer
        {
            UserId = customerId,
            VerificationLevel = "BASIC"
        });

        if (customerWalletId == null)
        {
            db.Wallets.Add(new Wallet
            {
                Id = walletId,
                OwnerUserId = customerId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 1000m,
                HeldBalance = 0m,
                UpdatedAt = now
            });
        }

        db.Payments.Add(new Payment
        {
            Id = paymentId,
            ReferenceCode = $"PAY-{paymentId:N}"[..20],
            IdempotencyKey = $"wallet-test-pay-{paymentId:N}",
            RequestPayloadHash = new string('0', 64),
            CustomerId = customerId,
            WalletId = walletId,
            ServiceId = Guid.NewGuid(),
            BillAmount = amount,
            FeeAmount = 0m,
            TotalAmount = amount,
            CommissionAmount = 0m,
            Status = "INITIATED",
            CreatedAt = now,
            UpdatedAt = now
        });

        await db.SaveChangesAsync();
    }
}
