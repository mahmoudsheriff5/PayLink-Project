using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.FeesCommissions.Services;
using PayLinkApi.Modules.PaymentProcessing.Entities;
using PayLinkApi.Modules.AccountsWallet.Services;

public class AgentCommissionServiceTests
{
    [Fact]
    public async Task CreditCommissionForCompletedPaymentAsync_OnlyCreditsOnceAfterCompletion()
    {
        var connectionString = Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");
        Assert.False(
            string.IsNullOrWhiteSpace(connectionString),
            "PAYLINK_TEST_CONNECTION environment variable is missing.");

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var now = DateTime.UtcNow;
        var paymentId = Guid.NewGuid();
        var agentId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var agentWalletId = Guid.NewGuid();
        var customerWalletId = Guid.NewGuid();
        var suffix = Guid.NewGuid().ToString("N");

        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Users.AddRange(
                new User
                {
                    Id = agentId,
                    FullName = "Commission Test Agent",
                    Phone = $"011{suffix[..8]}",
                    Email = $"commission-agent-{suffix}@test.local",
                    PasswordHash = "test-hash",
                    Status = "ACTIVE",
                    CreatedAt = now,
                    UpdatedAt = now
                },
                new User
                {
                    Id = customerId,
                    FullName = "Commission Test Customer",
                    Phone = $"012{suffix[..8]}",
                    Email = $"commission-customer-{suffix}@test.local",
                    PasswordHash = "test-hash",
                    Status = "ACTIVE",
                    CreatedAt = now,
                    UpdatedAt = now
                });

            setupDb.Agents.Add(new Agent
            {
                UserId = agentId,
                TerminalId = $"commission-{suffix[..12]}",
                CommissionRate = 0.4m
            });
            setupDb.Customers.Add(new Customer
            {
                UserId = customerId,
                VerificationLevel = "BASIC"
            });
            setupDb.Wallets.AddRange(
                new Wallet
                {
                    Id = agentWalletId,
                    OwnerUserId = agentId,
                    WalletType = "AGENT_COMMISSION",
                    Currency = "EGP",
                    AvailableBalance = 100m,
                    HeldBalance = 0m,
                    UpdatedAt = now
                },
                new Wallet
                {
                    Id = customerWalletId,
                    OwnerUserId = customerId,
                    WalletType = "CUSTOMER",
                    Currency = "EGP",
                    AvailableBalance = 100m,
                    HeldBalance = 0m,
                    UpdatedAt = now
                });
            setupDb.Payments.Add(new Payment
            {
                Id = paymentId,
                ReferenceCode = $"PAY-{paymentId:N}"[..20],
                IdempotencyKey = $"commission-test-{paymentId:N}",
                RequestPayloadHash = new string('0', 64),
                CustomerId = customerId,
                AgentId = agentId,
                WalletId = customerWalletId,
                ServiceId = Guid.NewGuid(),
                BillAmount = 100m,
                FeeAmount = 3.33m,
                TotalAmount = 103.33m,
                CommissionAmount = 0m,
                Status = "INITIATED",
                CreatedAt = now,
                UpdatedAt = now
            });

            await setupDb.SaveChangesAsync();
        }

        await using (var db = new PayLinkDbContext(options))
        {
            var service = new AgentCommissionService(db, new WalletService(db));

            var beforeCompletion = await service.CreditCommissionForCompletedPaymentAsync(paymentId);
            Assert.False(beforeCompletion.IsSuccess);
            Assert.Equal("PAYMENT_NOT_COMPLETED", beforeCompletion.ErrorCode);

            var payment = await db.Payments.SingleAsync(p => p.Id == paymentId);
            payment.Status = "COMPLETED";
            payment.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();

            var firstCredit = await service.CreditCommissionForCompletedPaymentAsync(paymentId);
            var duplicateCredit = await service.CreditCommissionForCompletedPaymentAsync(paymentId);

            Assert.True(firstCredit.IsSuccess, firstCredit.ErrorMessage);
            Assert.Equal(1.33m, firstCredit.Data);
            Assert.True(duplicateCredit.IsSuccess, duplicateCredit.ErrorMessage);
            Assert.Equal(1.33m, duplicateCredit.Data);
        }

        await using var verifyDb = new PayLinkDbContext(options);
        var wallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.Id == agentWalletId);
        var paymentResult = await verifyDb.Payments.AsNoTracking().SingleAsync(p => p.Id == paymentId);
        var entries = await verifyDb.LedgerEntries
            .AsNoTracking()
            .Where(e => e.PaymentId == paymentId && e.EntryType == "AGENT_COMMISSION")
            .ToListAsync();

        Assert.Equal(101.33m, wallet.AvailableBalance);
        Assert.Equal(1.33m, paymentResult.CommissionAmount);
        Assert.Single(entries);
        Assert.Equal(1.33m, entries[0].Amount);
    }
}
