
using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.AccountsWallet.Services;
using Xunit;

// Integration tests for successful wallet top-up operations.
public class WalletTopUpServiceTests
{
    [Fact]
    public async Task TopUpAsync_SimulatedCardSuccess_CreditsWalletAndCreatesRecords()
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

        var customerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var amount = 250m;
        var idempotencyKey = $"topup-{Guid.NewGuid():N}";

        // Creates a customer and an empty wallet for the test.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Users.Add(new User
            {
                Id = customerId,
                FullName = "Top Up Test Customer",
                Phone = $"010{Guid.NewGuid().ToString("N")[..8]}",
                Email = $"topup-{customerId:N}@test.local",
                PasswordHash = "test-hash",
                Status = "ACTIVE",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });

            setupDb.Customers.Add(new Customer
            {
                UserId = customerId,
                VerificationLevel = "BASIC"
            });

            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                OwnerUserId = customerId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 0m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }

        // Processes a successful simulated card top-up.
        Guid topUpId;

        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletTopUpService(db);

            var result = await service.TopUpAsync(
                customerId,
                walletId,
                null,
                amount,
                "SIMULATED_CARD",
                idempotencyKey);

            Assert.True(result.IsSuccess, result.ErrorMessage);

            topUpId = result.Data;
            Assert.NotEqual(Guid.Empty, topUpId);
        }

        // Verifies the wallet balance was increased by 250 EGP.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(250m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);

        // Verifies the successful top-up record.
        var topUp = await verificationDb.WalletTopUps
            .AsNoTracking()
            .SingleAsync(t => t.Id == topUpId);

        Assert.Equal(customerId, topUp.CustomerId);
        Assert.Equal(walletId, topUp.WalletId);
        Assert.Equal("SIMULATED_CARD", topUp.Method);
        Assert.Equal("SUCCESS", topUp.Status);
        Assert.Equal(amount, topUp.Amount);

        // Verifies exactly one TOP_UP ledger entry was created.
        var entries = await verificationDb.LedgerEntries
            .Where(e => e.TopUpId == topUpId)
            .ToListAsync();

        var entry = Assert.Single(entries);

        Assert.Equal("TOP_UP", entry.EntryType);
        Assert.Equal("AVAILABLE", entry.BalanceBucket);
        Assert.Equal(amount, entry.Amount);

        // Verifies the top-up was audited.
        Assert.True(await verificationDb.AuditLogs
            .AnyAsync(a =>
                a.EntityId == topUpId &&
                a.Action == "TOP_UP_COMPLETED"));
    }

    [Fact]
    public async Task TopUpAsync_SimulatedCardDeclined_DoesNotCreditWallet()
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

        var customerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var amount = 200m;
        var idempotencyKey = $"declined-{Guid.NewGuid():N}";

        // Creates a customer and an empty wallet.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Users.Add(new User
            {
                Id = customerId,
                FullName = "Declined Card Test",
                Phone = $"010{Guid.NewGuid().ToString("N")[..8]}",
                Email = $"declined-{customerId:N}@test.local",
                PasswordHash = "test-hash",
                Status = "ACTIVE",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });

            setupDb.Customers.Add(new Customer
            {
                UserId = customerId,
                VerificationLevel = "BASIC"
            });

            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                OwnerUserId = customerId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 0m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }

        // Simulates a declined card payment.
        Guid topUpId;

        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletTopUpService(db);

            var result = await service.TopUpAsync(
                customerId,
                walletId,
                null,
                amount,
                "SIMULATED_CARD",
                idempotencyKey,
                simulateDecline: true);

            Assert.False(result.IsSuccess);
            Assert.Equal("CARD_DECLINED", result.ErrorCode);

            topUpId = result.Data;
            Assert.NotEqual(Guid.Empty, topUpId);
        }

        // Verifies that the wallet balance remains unchanged.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(0m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);

        // Verifies that the failed top-up record was saved.
        var topUp = await verificationDb.WalletTopUps
            .AsNoTracking()
            .SingleAsync(t => t.Id == topUpId);

        Assert.Equal("FAILED", topUp.Status);
        Assert.Equal(amount, topUp.Amount);

        // Confirms that no ledger entry was created.
        var entries = await verificationDb.LedgerEntries
            .Where(e => e.TopUpId == topUpId)
            .ToListAsync();

        Assert.Empty(entries);

        // Confirms that the declined payment was audited.
        Assert.True(await verificationDb.AuditLogs
            .AnyAsync(a =>
                a.EntityId == topUpId &&
                a.Action == "TOP_UP_DECLINED"));
    }

    [Fact]
    public async Task TopUpAsync_DuplicateRequest_DoesNotCreditTwice()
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

        var customerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var amount = 300m;
        var idempotencyKey = $"duplicate-{Guid.NewGuid():N}";

        // Creates a customer and an empty wallet.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Users.Add(new User
            {
                Id = customerId,
                FullName = "Duplicate TopUp Test",
                Phone = $"010{Guid.NewGuid().ToString("N")[..8]}",
                Email = $"duplicate-{customerId:N}@test.local",
                PasswordHash = "test-hash",
                Status = "ACTIVE",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });

            setupDb.Customers.Add(new Customer
            {
                UserId = customerId,
                VerificationLevel = "BASIC"
            });

            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                OwnerUserId = customerId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 0m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }

        // Processes the first top-up request.
        Guid firstTopUpId;

        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletTopUpService(db);

            var result = await service.TopUpAsync(
                customerId,
                walletId,
                null,
                amount,
                "SIMULATED_CARD",
                idempotencyKey);

            Assert.True(result.IsSuccess, result.ErrorMessage);
            firstTopUpId = result.Data;
        }

        // Submits the exact same request again.
        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletTopUpService(db);

            var result = await service.TopUpAsync(
                customerId,
                walletId,
                null,
                amount,
                "SIMULATED_CARD",
                idempotencyKey);

            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.Equal(firstTopUpId, result.Data);
        }

        // Verifies that the wallet was credited only once.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(300m, wallet.AvailableBalance);

        // Verifies that only one top-up record exists.
        var topUps = await verificationDb.WalletTopUps
            .Where(t => t.IdempotencyKey == idempotencyKey)
            .ToListAsync();

        Assert.Single(topUps);

        // Verifies that only one ledger entry exists.
        var entries = await verificationDb.LedgerEntries
            .Where(e => e.TopUpId == firstTopUpId)
            .ToListAsync();

        Assert.Single(entries);
        Assert.Equal(300m, entries[0].Amount);

        // Verifies that only one audit record exists.
        var auditCount = await verificationDb.AuditLogs
            .CountAsync(a =>
                a.EntityId == firstTopUpId &&
                a.Action == "TOP_UP_COMPLETED");

        Assert.Equal(1, auditCount);
    }

    [Fact]
    public async Task TopUpAsync_ReusedKeyWithDifferentAmount_ReturnsConflict()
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

        var customerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var idempotencyKey = $"conflict-{Guid.NewGuid():N}";

        // Creates a customer and an empty wallet.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Users.Add(new User
            {
                Id = customerId,
                FullName = "Idempotency Conflict Test",
                Phone = $"010{Guid.NewGuid().ToString("N")[..8]}",
                Email = $"conflict-{customerId:N}@test.local",
                PasswordHash = "test-hash",
                Status = "ACTIVE",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });

            setupDb.Customers.Add(new Customer
            {
                UserId = customerId,
                VerificationLevel = "BASIC"
            });

            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                OwnerUserId = customerId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 0m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }

        // Processes the original 300 EGP top-up.
        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletTopUpService(db);

            var result = await service.TopUpAsync(
                customerId,
                walletId,
                null,
                300m,
                "SIMULATED_CARD",
                idempotencyKey);

            Assert.True(result.IsSuccess, result.ErrorMessage);
        }

        // Reuses the same key but changes the amount to 400 EGP.
        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletTopUpService(db);

            var result = await service.TopUpAsync(
                customerId,
                walletId,
                null,
                400m,
                "SIMULATED_CARD",
                idempotencyKey);

            Assert.False(result.IsSuccess);
            Assert.Equal("IDEMPOTENCY_CONFLICT", result.ErrorCode);
        }

        // Verifies that the original balance remains unchanged.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(300m, wallet.AvailableBalance);

        // Confirms that only the original top-up was recorded.
        var topUps = await verificationDb.WalletTopUps
            .Where(t => t.IdempotencyKey == idempotencyKey)
            .ToListAsync();

        var topUp = Assert.Single(topUps);
        Assert.Equal(300m, topUp.Amount);

        // Confirms that only one ledger entry exists.
        var entries = await verificationDb.LedgerEntries
            .Where(e => e.TopUpId == topUp.Id)
            .ToListAsync();

        Assert.Single(entries);
        Assert.Equal(300m, entries[0].Amount);

        // Confirms that only one successful audit record exists.
        var auditCount = await verificationDb.AuditLogs
            .CountAsync(a =>
                a.EntityId == topUp.Id &&
                a.Action == "TOP_UP_COMPLETED");

        Assert.Equal(1, auditCount);
    }

    [Fact]
    public async Task TopUpAsync_AgentCashSuccess_CreditsWalletAndRecordsAgent()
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

        var customerId = Guid.NewGuid();
        var agentId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var amount = 400m;
        var idempotencyKey = $"agent-cash-{Guid.NewGuid():N}";

        // Creates the customer, agent, and customer wallet.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            var customerUser = new User
            {
                Id = customerId,
                FullName = "Agent Cash Test Customer",
                Phone = $"010{Guid.NewGuid().ToString("N")[..8]}",
                Email = $"agentcash-customer-{customerId:N}@test.local",
                PasswordHash = "test-hash",
                Status = "ACTIVE",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            var agentUser = new User
            {
                Id = agentId,
                FullName = "Agent Cash Test Agent",
                Phone = $"011{Guid.NewGuid().ToString("N")[..8]}",
                Email = $"agentcash-agent-{agentId:N}@test.local",
                PasswordHash = "test-hash",
                Status = "ACTIVE",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            setupDb.Users.AddRange(customerUser, agentUser);

            setupDb.Customers.Add(new Customer
            {
                UserId = customerId,
                VerificationLevel = "BASIC"
            });

            setupDb.Agents.Add(new Agent
            {
                UserId = agentId,
                TerminalId = $"TERM-{agentId:N}",
                CommissionRate = 0.05m
            });

            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                OwnerUserId = customerId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 0m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }

        // Processes the customer's cash top-up through the registered agent.
        Guid topUpId;

        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletTopUpService(db);

            var result = await service.TopUpAsync(
                customerId,
                walletId,
                agentId,
                amount,
                "AGENT_CASH",
                idempotencyKey);

            Assert.True(result.IsSuccess, result.ErrorMessage);

            topUpId = result.Data;
            Assert.NotEqual(Guid.Empty, topUpId);
        }

        // Verifies that the customer's wallet received the cash amount.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(400m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);

        // Verifies the top-up record identifies the correct agent.
        var topUp = await verificationDb.WalletTopUps
            .AsNoTracking()
            .SingleAsync(t => t.Id == topUpId);

        Assert.Equal("AGENT_CASH", topUp.Method);
        Assert.Equal("SUCCESS", topUp.Status);
        Assert.Equal(agentId, topUp.AgentId);
        Assert.Equal(amount, topUp.Amount);

        // Verifies the top-up ledger entry.
        var entries = await verificationDb.LedgerEntries
            .Where(e => e.TopUpId == topUpId)
            .ToListAsync();

        var entry = Assert.Single(entries);

        Assert.Equal("TOP_UP", entry.EntryType);
        Assert.Equal("AVAILABLE", entry.BalanceBucket);
        Assert.Equal(amount, entry.Amount);

        // Verifies that the agent is recorded as the audit actor.
        var audit = await verificationDb.AuditLogs
            .SingleAsync(a =>
                a.EntityId == topUpId &&
                a.Action == "TOP_UP_COMPLETED");

        Assert.Equal(agentId, audit.ActorUserId);
        Assert.Equal("AGENT", audit.ActorType);
    }

    [Fact]
    public async Task TopUpAsync_UnregisteredAgent_RejectsCashTopUp()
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

        var customerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var unregisteredAgentId = Guid.NewGuid();
        var idempotencyKey = $"invalid-agent-{Guid.NewGuid():N}";

        // Creates a customer and wallet without registering an agent.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Users.Add(new User
            {
                Id = customerId,
                FullName = "Unregistered Agent Test",
                Phone = $"010{Guid.NewGuid().ToString("N")[..8]}",
                Email = $"invalid-agent-{customerId:N}@test.local",
                PasswordHash = "test-hash",
                Status = "ACTIVE",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });

            setupDb.Customers.Add(new Customer
            {
                UserId = customerId,
                VerificationLevel = "BASIC"
            });

            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                OwnerUserId = customerId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 100m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }

        // Attempts a cash top-up using an unregistered agent ID.
        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletTopUpService(db);

            var result = await service.TopUpAsync(
                customerId,
                walletId,
                unregisteredAgentId,
                200m,
                "AGENT_CASH",
                idempotencyKey);

            Assert.False(result.IsSuccess);
            Assert.Equal("AGENT_NOT_FOUND", result.ErrorCode);
        }

        // Verifies that the customer's balance remains unchanged.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(100m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);

        // Confirms that no top-up record was saved.
        Assert.False(await verificationDb.WalletTopUps
            .AnyAsync(t => t.IdempotencyKey == idempotencyKey));

        // Confirms that no ledger entry was created.
        Assert.Empty(await verificationDb.LedgerEntries
            .Where(e => e.IdempotencyKey.StartsWith("topup:"))
            .Where(e => e.WalletId == walletId)
            .ToListAsync());

        // Confirms that no audit record was created for this rejected request.
        Assert.False(await verificationDb.AuditLogs
            .AnyAsync(a => a.ActorUserId == unregisteredAgentId));
    }

    [Fact]
    public async Task TopUpAsync_DuplicateAgentCash_DoesNotCreditTwice()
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

        var customerId = Guid.NewGuid();
        var agentId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var amount = 500m;
        var idempotencyKey = $"duplicate-cash-{Guid.NewGuid():N}";

        // Creates the customer, registered agent, and customer wallet.
        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Users.AddRange(
                new User
                {
                    Id = customerId,
                    FullName = "Duplicate Cash Customer",
                    Phone = $"010{Guid.NewGuid().ToString("N")[..8]}",
                    Email = $"duplicate-cash-customer-{customerId:N}@test.local",
                    PasswordHash = "test-hash",
                    Status = "ACTIVE",
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                },
                new User
                {
                    Id = agentId,
                    FullName = "Duplicate Cash Agent",
                    Phone = $"011{Guid.NewGuid().ToString("N")[..8]}",
                    Email = $"duplicate-cash-agent-{agentId:N}@test.local",
                    PasswordHash = "test-hash",
                    Status = "ACTIVE",
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                });

            setupDb.Customers.Add(new Customer
            {
                UserId = customerId,
                VerificationLevel = "BASIC"
            });

            setupDb.Agents.Add(new Agent
            {
                UserId = agentId,
                TerminalId = $"TERM-{agentId:N}",
                CommissionRate = 0.05m
            });

            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                OwnerUserId = customerId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 0m,
                HeldBalance = 0m,
                UpdatedAt = DateTime.UtcNow
            });

            await setupDb.SaveChangesAsync();
        }

        // Processes the first agent cash top-up.
        Guid firstTopUpId;

        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletTopUpService(db);

            var result = await service.TopUpAsync(
                customerId,
                walletId,
                agentId,
                amount,
                "AGENT_CASH",
                idempotencyKey);

            Assert.True(result.IsSuccess, result.ErrorMessage);
            firstTopUpId = result.Data;
        }

        // Submits the exact same cash top-up request again.
        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletTopUpService(db);

            var result = await service.TopUpAsync(
                customerId,
                walletId,
                agentId,
                amount,
                "AGENT_CASH",
                idempotencyKey);

            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.Equal(firstTopUpId, result.Data);
        }

        // Verifies that the customer received the money only once.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(500m, wallet.AvailableBalance);

        // Verifies that only one top-up record exists.
        var topUps = await verificationDb.WalletTopUps
            .Where(t => t.IdempotencyKey == idempotencyKey)
            .ToListAsync();

        var topUp = Assert.Single(topUps);

        Assert.Equal(firstTopUpId, topUp.Id);
        Assert.Equal(agentId, topUp.AgentId);
        Assert.Equal("AGENT_CASH", topUp.Method);

        // Verifies that only one ledger entry exists.
        var entries = await verificationDb.LedgerEntries
            .Where(e => e.TopUpId == firstTopUpId)
            .ToListAsync();

        Assert.Single(entries);
        Assert.Equal(500m, entries[0].Amount);

        // Verifies that only one audit record exists.
        var audits = await verificationDb.AuditLogs
            .Where(a =>
                a.EntityId == firstTopUpId &&
                a.Action == "TOP_UP_COMPLETED")
            .ToListAsync();

        var audit = Assert.Single(audits);
        Assert.Equal(agentId, audit.ActorUserId);
        Assert.Equal("AGENT", audit.ActorType);
    }

    [Theory]
    [InlineData(0, false, false, "valid-key")]
    [InlineData(-10, false, false, "valid-key")]
    [InlineData(100, true, false, "valid-key")]
    [InlineData(100, false, true, "valid-key")]
    [InlineData(100, false, false, "")]
    [InlineData(100, false, false, "   ")]
    public async Task TopUpAsync_InvalidInput_ReturnsInvalidInput(
        decimal amount,
        bool emptyCustomerId,
        bool emptyWalletId,
        string idempotencyKey)


    {
        // Creates the service using the isolated test database.
        var options = CreateTestOptions();

        await using var db = new PayLinkDbContext(options);
        var service = new WalletTopUpService(db);

        var result = await service.TopUpAsync(
            emptyCustomerId ? Guid.Empty : Guid.NewGuid(),
            emptyWalletId ? Guid.Empty : Guid.NewGuid(),
            null,
            amount,
            "SIMULATED_CARD",
            idempotencyKey);

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_INPUT", result.ErrorCode);
    }

    [Fact]
    public async Task TopUpAsync_IdempotencyKeyTooLong_ReturnsInvalidInput()
    {
        // Tests the maximum allowed idempotency key length.
        var options = CreateTestOptions();

        await using var db = new PayLinkDbContext(options);
        var service = new WalletTopUpService(db);

        var result = await service.TopUpAsync(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            100m,
            "SIMULATED_CARD",
            new string('x', 101));

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_INPUT", result.ErrorCode);
    }

    [Fact]
    public async Task TopUpAsync_UnsupportedMethod_ReturnsInvalidMethod()
    {
        // Rejects payment methods that PayLink does not support.
        var options = CreateTestOptions();

        await using var db = new PayLinkDbContext(options);
        var service = new WalletTopUpService(db);

        var result = await service.TopUpAsync(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            100m,
            "BITCOIN",
            $"invalid-method-{Guid.NewGuid():N}");

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_METHOD", result.ErrorCode);
    }

    [Fact]
    public async Task TopUpAsync_AgentCashWithoutAgent_ReturnsAgentRequired()
    {
        // Ensures cash top-ups always identify the responsible agent.
        var options = CreateTestOptions();

        await using var db = new PayLinkDbContext(options);
        var service = new WalletTopUpService(db);

        var result = await service.TopUpAsync(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            100m,
            "AGENT_CASH",
            $"missing-agent-{Guid.NewGuid():N}");

        Assert.False(result.IsSuccess);
        Assert.Equal("AGENT_REQUIRED", result.ErrorCode);
    }

    [Fact]
    public async Task TopUpAsync_CardTopUpWithAgent_ReturnsInvalidAgent()
    {
        // Ensures card top-ups cannot include an agent ID.
        var options = CreateTestOptions();

        await using var db = new PayLinkDbContext(options);
        var service = new WalletTopUpService(db);

        var result = await service.TopUpAsync(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            100m,
            "SIMULATED_CARD",
            $"card-agent-{Guid.NewGuid():N}");

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_AGENT", result.ErrorCode);
    }

    [Fact]
    public async Task TopUpAsync_CashTopUpWithDeclineFlag_ReturnsInvalidInput()
    {
        // Prevents card-decline simulation from being used for cash top-ups.
        var options = CreateTestOptions();

        await using var db = new PayLinkDbContext(options);
        var service = new WalletTopUpService(db);

        var result = await service.TopUpAsync(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            100m,
            "AGENT_CASH",
            $"cash-decline-{Guid.NewGuid():N}",
            simulateDecline: true);

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_INPUT", result.ErrorCode);
    }

    [Fact]
    public async Task TopUpAsync_NonexistentWallet_ReturnsWalletNotFound()
    {
        // Rejects a top-up when the requested wallet does not exist.
        var options = CreateTestOptions();

        await using var db = new PayLinkDbContext(options);
        var service = new WalletTopUpService(db);

        var result = await service.TopUpAsync(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            100m,
            "SIMULATED_CARD",
            $"missing-wallet-{Guid.NewGuid():N}");

        Assert.False(result.IsSuccess);
        Assert.Equal("WALLET_NOT_FOUND", result.ErrorCode);
    }

    [Fact]
    public async Task TopUpAsync_NonexistentCustomer_ReturnsCustomerNotFound()
    {
        // Creates a user and wallet without registering a customer record.
        var options = CreateTestOptions();

        var customerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();

        await CreateCustomerAndWalletAsync(
            options,
            customerId,
            walletId,
            createCustomer: false);

        await using var db = new PayLinkDbContext(options);
        var service = new WalletTopUpService(db);

        var result = await service.TopUpAsync(
            customerId,
            walletId,
            null,
            100m,
            "SIMULATED_CARD",
            $"missing-customer-{Guid.NewGuid():N}");

        Assert.False(result.IsSuccess);
        Assert.Equal("CUSTOMER_NOT_FOUND", result.ErrorCode);
    }

    [Theory]
    [InlineData(true, "CUSTOMER")]
    [InlineData(false, "AGENT")]
    public async Task TopUpAsync_InvalidWalletOwnership_ReturnsOwnershipError(
        bool differentOwner,
        string walletType)
    {
        // Checks both incorrect wallet ownership and incorrect wallet type.
        var options = CreateTestOptions();

        var customerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var otherOwnerId = Guid.NewGuid();

        await CreateCustomerAndWalletAsync(
            options,
            customerId,
            walletId,
            walletType: walletType,
            walletOwnerId: differentOwner ? otherOwnerId : customerId);

        await using var db = new PayLinkDbContext(options);
        var service = new WalletTopUpService(db);

        var result = await service.TopUpAsync(
            customerId,
            walletId,
            null,
            100m,
            "SIMULATED_CARD",
            $"ownership-{Guid.NewGuid():N}");

        Assert.False(result.IsSuccess);
        Assert.Equal("WALLET_OWNERSHIP_ERROR", result.ErrorCode);
    }

    [Fact]
    public async Task TopUpAsync_UnsupportedCurrency_ReturnsUnsupportedCurrency()
    {
        // Ensures the top-up service only processes EGP wallets.
        var options = CreateTestOptions();

        var customerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();

        await CreateCustomerAndWalletAsync(
            options,
            customerId,
            walletId,
            currency: "USD");

        await using var db = new PayLinkDbContext(options);
        var service = new WalletTopUpService(db);

        var result = await service.TopUpAsync(
            customerId,
            walletId,
            null,
            100m,
            "SIMULATED_CARD",
            $"currency-{Guid.NewGuid():N}");

        Assert.False(result.IsSuccess);
        Assert.Equal("UNSUPPORTED_CURRENCY", result.ErrorCode);
    }

    [Fact]
    public async Task TopUpAsync_DuplicateDeclinedRequest_DoesNotCreateDuplicateRecords()
    {
        // Creates a customer and wallet for the declined-request test.
        var options = CreateTestOptions();

        var customerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var idempotencyKey = $"declined-duplicate-{Guid.NewGuid():N}";

        await CreateCustomerAndWalletAsync(
            options,
            customerId,
            walletId);

        Guid firstTopUpId;

        // Processes the first declined card request.
        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletTopUpService(db);

            var result = await service.TopUpAsync(
                customerId,
                walletId,
                null,
                200m,
                "SIMULATED_CARD",
                idempotencyKey,
                simulateDecline: true);

            Assert.False(result.IsSuccess);
            Assert.Equal("CARD_DECLINED", result.ErrorCode);

            firstTopUpId = result.Data;
        }

        // Repeats the same declined request using the same idempotency key.
        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletTopUpService(db);

            var result = await service.TopUpAsync(
                customerId,
                walletId,
                null,
                200m,
                "SIMULATED_CARD",
                idempotencyKey,
                simulateDecline: true);

            Assert.False(result.IsSuccess);
            Assert.Equal("CARD_DECLINED", result.ErrorCode);
            Assert.Equal(firstTopUpId, result.Data);
        }

        // Verifies that the repeated request created no duplicate records.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(0m, wallet.AvailableBalance);

        var topUps = await verificationDb.WalletTopUps
            .Where(t => t.IdempotencyKey == idempotencyKey)
            .ToListAsync();

        Assert.Single(topUps);

        var ledgerEntries = await verificationDb.LedgerEntries
            .Where(e => e.TopUpId == firstTopUpId)
            .ToListAsync();

        Assert.Empty(ledgerEntries);

        var auditCount = await verificationDb.AuditLogs
            .CountAsync(a =>
                a.EntityId == firstTopUpId &&
                a.Action == "TOP_UP_DECLINED");

        Assert.Equal(1, auditCount);
    }

    // Creates reusable database options for the integration tests.


    [Fact]
    public async Task TopUpAsync_ManuallyBlockedCustomer_IsRejected()
    {
        // Creates a customer and wallet, then manually blocks the customer.
        var options = CreateTestOptions();

        var customerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var idempotencyKey = $"blocked-{Guid.NewGuid():N}";

        await CreateCustomerAndWalletAsync(
            options,
            customerId,
            walletId);

        await using (var blockDb = new PayLinkDbContext(options))
        {
            var customer = await blockDb.Customers
                .SingleAsync(c => c.UserId == customerId);

            customer.ManualBlockReason = "Suspicious activity.";

            await blockDb.SaveChangesAsync();
        }

        // Attempts a card top-up while the customer is blocked.
        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletTopUpService(db);

            var result = await service.TopUpAsync(
                customerId,
                walletId,
                null,
                100m,
                "SIMULATED_CARD",
                idempotencyKey);

            Assert.False(result.IsSuccess);
            Assert.Equal("CUSTOMER_MANUALLY_BLOCKED", result.ErrorCode);
        }

        // Verifies that the rejected request created no financial records.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(0m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);

        Assert.Empty(await verificationDb.WalletTopUps
            .Where(t => t.IdempotencyKey == idempotencyKey)
            .ToListAsync());

        Assert.Empty(await verificationDb.LedgerEntries
            .Where(e => e.WalletId == walletId)
            .ToListAsync());
    }

    [Fact]
    public async Task TopUpAsync_BlockedCustomerReplaysOldKey_IsRejected()
    {
        // Creates a customer and wallet for the original successful top-up.
        var options = CreateTestOptions();

        var customerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var amount = 100m;
        var idempotencyKey = $"blocked-replay-{Guid.NewGuid():N}";

        await CreateCustomerAndWalletAsync(
            options,
            customerId,
            walletId);

        // Processes the original successful top-up.
        Guid originalTopUpId;

        await using (var db = new PayLinkDbContext(options))
        {
            var service = new WalletTopUpService(db);

            var result = await service.TopUpAsync(
                customerId,
                walletId,
                null,
                amount,
                "SIMULATED_CARD",
                idempotencyKey);

            Assert.True(result.IsSuccess, result.ErrorMessage);

            originalTopUpId = result.Data;
        }

        // Blocks the customer after the original top-up succeeds.
        await using (var blockDb = new PayLinkDbContext(options))
        {
            var customer = await blockDb.Customers
                .SingleAsync(c => c.UserId == customerId);

            customer.ManualBlockReason = "Manual Support restriction.";

            await blockDb.SaveChangesAsync();
        }

        // Retries the exact same request using the original idempotency key.
        await using (var retryDb = new PayLinkDbContext(options))
        {
            var service = new WalletTopUpService(retryDb);

            var result = await service.TopUpAsync(
                customerId,
                walletId,
                null,
                amount,
                "SIMULATED_CARD",
                idempotencyKey);

            Assert.False(result.IsSuccess);
            Assert.Equal("CUSTOMER_MANUALLY_BLOCKED", result.ErrorCode);
        }

        // Verifies that replaying the old request did not credit the wallet again.
        await using var verificationDb = new PayLinkDbContext(options);

        var wallet = await verificationDb.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(100m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);

        // Confirms that only the original top-up exists.
        var topUps = await verificationDb.WalletTopUps
            .Where(t => t.IdempotencyKey == idempotencyKey)
            .ToListAsync();

        var topUp = Assert.Single(topUps);
        Assert.Equal(originalTopUpId, topUp.Id);

        // Confirms that only the original ledger entry exists.
        var ledgerEntries = await verificationDb.LedgerEntries
            .Where(e => e.TopUpId == originalTopUpId)
            .ToListAsync();

        Assert.Single(ledgerEntries);
        Assert.Equal(100m, ledgerEntries[0].Amount);
    }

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

    // Creates a test user, optional customer record, and wallet.
    private static async Task CreateCustomerAndWalletAsync(
        DbContextOptions<PayLinkDbContext> options,
        Guid customerId,
        Guid walletId,
        string currency = "EGP",
        string walletType = "CUSTOMER",
        Guid? walletOwnerId = null,
        bool createCustomer = true)
    {
        var ownerId = walletOwnerId ?? customerId;

        await using var db = new PayLinkDbContext(options);

        foreach (var userId in new[] { customerId, ownerId }.Distinct())
        {
            db.Users.Add(new User
            {
                Id = userId,
                FullName = "Top-Up Validation Test",
                Phone = $"010{Guid.NewGuid().ToString("N")[..8]}",
                Email = $"topup-validation-{userId:N}@test.local",
                PasswordHash = "test-hash",
                Status = "ACTIVE",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
        }

        if (createCustomer)
        {
            db.Customers.Add(new Customer
            {
                UserId = customerId,
                VerificationLevel = "BASIC"
            });
        }

        db.Wallets.Add(new Wallet
        {
            Id = walletId,
            OwnerUserId = ownerId,
            WalletType = walletType,
            Currency = currency,
            AvailableBalance = 0m,
            HeldBalance = 0m,
            UpdatedAt = DateTime.UtcNow
        });

        await db.SaveChangesAsync();
    }

}
