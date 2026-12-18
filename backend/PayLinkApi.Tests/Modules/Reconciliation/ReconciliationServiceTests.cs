using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.BillerCatalog.Entities;
using PayLinkApi.Modules.PaymentProcessing.Entities;
using PayLinkApi.Modules.Reconciliation.DTOs;
using PayLinkApi.Modules.Reconciliation.Services;
using Xunit;

namespace PayLinkApi.Tests.Modules.Reconciliation;

public sealed class ReconciliationServiceTests
{
    // Hard Case #7: Nightly settlement file lists a payment PayLink has as FAILED ->
    // flagged as MISMATCH in reconciliation report for support review, without modifying payment or wallet.
    [Fact]
    public async Task HardCase7_SettlementListsFailedPayment_FlagsMismatchWithoutMutatingPaymentOrWallet()
    {
        var options = CreateMySqlOptions();
        var settlementDate = new DateOnly(2026, 12, 18);
        var fixture = await SeedReconciliationFixtureAsync(options, settlementDate);

        var csv = $"""
            biller_reference,settled_amount
            {fixture.FailedPaymentBillerRef},250.00
            """;

        Guid batchId;
        await using (var db = new PayLinkDbContext(options))
        {
            var service = new ReconciliationService(db, new AuditLogService(db));
            var result = await service.ProcessSettlementBatchAsync(
                new CreateSettlementBatchRequestDto(
                    fixture.BillerId,
                    BillerCode: null,
                    settlementDate,
                    "electroco-2026-12-18.csv",
                    CsvContent: csv),
                actorUserId: null);

            Assert.True(result.IsSuccess, result.ErrorMessage);
            var report = result.Data!;
            batchId = report.BatchId;

            Assert.Equal("COMPLETED", report.Status);
            Assert.Equal(1, report.MismatchCount);

            var mismatch = Assert.Single(report.Records, r => r.PaymentId == fixture.FailedPaymentId);
            Assert.Equal("MISMATCH", mismatch.ReconciliationStatus);
            Assert.Contains("FAILED", mismatch.DiscrepancyNotes);
        }

        // Verify payment status and wallet balance were NOT silently mutated.
        await using var verifyDb = new PayLinkDbContext(options);
        var failedPayment = await verifyDb.Payments.AsNoTracking().SingleAsync(p => p.Id == fixture.FailedPaymentId);
        Assert.Equal("FAILED", failedPayment.Status);

        var wallet = await verifyDb.Wallets.AsNoTracking().SingleAsync(w => w.Id == fixture.WalletId);
        Assert.Equal(1000.00m, wallet.AvailableBalance);
        Assert.Equal(0.00m, wallet.HeldBalance);

        // Verify report endpoint retrieval returns the persisted discrepancies.
        var queryService = new ReconciliationService(verifyDb, new AuditLogService(verifyDb));
        var fetched = await queryService.GetBatchReportAsync(batchId);
        Assert.True(fetched.IsSuccess);
        Assert.Equal(1, fetched.Data!.MismatchCount);
    }

    // US-26: Verifies MATCHED, MISSING_IN_PAYLINK, and MISSING_IN_BILLER classifications in one batch.
    [Fact]
    public async Task ProcessSettlementBatchAsync_ClassifiesMatchedMissingInPayLinkAndMissingInBiller()
    {
        var options = CreateMySqlOptions();
        var settlementDate = new DateOnly(2026, 12, 17);
        var fixture = await SeedReconciliationFixtureAsync(options, settlementDate, includeTwoCompletedPayments: true);

        var csv = $"""
            biller_reference,settled_amount
            {fixture.CompletedPayment1BillerRef},150.00
            UNKNOWN-BILLER-REF-999,80.00
            """;

        await using var db = new PayLinkDbContext(options);
        var service = new ReconciliationService(db, new AuditLogService(db));
        var result = await service.ProcessSettlementBatchAsync(
            new CreateSettlementBatchRequestDto(
                fixture.BillerId,
                BillerCode: null,
                settlementDate,
                "electroco-2026-12-17.csv",
                CsvContent: csv),
            actorUserId: null);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var report = result.Data!;

        Assert.Equal("COMPLETED", report.Status);
        Assert.Equal(1, report.MatchedCount);
        Assert.Equal(1, report.MissingInPayLinkCount);
        Assert.Equal(1, report.MissingInBillerCount);
        Assert.Equal(0, report.MismatchCount);

        Assert.Contains(report.Records, r => r.BillerReference == fixture.CompletedPayment1BillerRef && r.ReconciliationStatus == "MATCHED");
        Assert.Contains(report.Records, r => r.BillerReference == "UNKNOWN-BILLER-REF-999" && r.ReconciliationStatus == "MISSING_IN_PAYLINK");
        Assert.Contains(report.Records, r => r.PaymentId == fixture.CompletedPayment2Id && r.ReconciliationStatus == "MISSING_IN_BILLER");
    }

    // US-26 Scenario 2: Invalid CSV marks the batch FAILED and returns INVALID_SETTLEMENT_FILE.
    [Fact]
    public async Task ProcessSettlementBatchAsync_InvalidCsv_MarksBatchFailedAndReturnsError()
    {
        var options = CreateMySqlOptions();
        var settlementDate = new DateOnly(2026, 12, 18);
        var fixture = await SeedReconciliationFixtureAsync(options, settlementDate);

        await using var db = new PayLinkDbContext(options);
        var service = new ReconciliationService(db, new AuditLogService(db));
        var result = await service.ProcessSettlementBatchAsync(
            new CreateSettlementBatchRequestDto(
                fixture.BillerId,
                BillerCode: null,
                settlementDate,
                "corrupted.csv",
                CsvContent: "biller_reference,settled_amount\nELC-BAD,NOT_A_NUMBER"),
            actorUserId: null);

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_SETTLEMENT_FILE", result.ErrorCode);

        var failedBatch = await db.SettlementBatches
            .AsNoTracking()
            .FirstOrDefaultAsync(b => b.BillerId == fixture.BillerId && b.FileName == "corrupted.csv");
        Assert.NotNull(failedBatch);
        Assert.Equal("FAILED", failedBatch!.Status);
    }

    private static DbContextOptions<PayLinkDbContext> CreateMySqlOptions()
    {
        var connectionString = Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");
        Assert.False(string.IsNullOrWhiteSpace(connectionString), "PAYLINK_TEST_CONNECTION is missing.");

        return new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(connectionString!, new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;
    }

    private sealed record ReconciliationFixture(
        Guid BillerId,
        Guid WalletId,
        Guid FailedPaymentId,
        string FailedPaymentBillerRef,
        Guid? CompletedPayment1Id,
        string? CompletedPayment1BillerRef,
        Guid? CompletedPayment2Id);

    private static async Task<ReconciliationFixture> SeedReconciliationFixtureAsync(
        DbContextOptions<PayLinkDbContext> options,
        DateOnly settlementDate,
        bool includeTwoCompletedPayments = false)
    {
        var dayTimestamp = settlementDate.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
        var suffix = Guid.NewGuid().ToString("N");
        var customerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var failedPaymentId = Guid.NewGuid();
        var failedRef = $"ELC-FAIL-{suffix[..6].ToUpperInvariant()}";

        await using var db = new PayLinkDbContext(options);

        db.Users.Add(new User
        {
            Id = customerId,
            FullName = "Recon Test Customer",
            Phone = $"016{suffix[..8]}",
            Email = $"recon-{suffix}@test.local",
            PasswordHash = "hash",
            Status = "ACTIVE",
            CreatedAt = dayTimestamp,
            UpdatedAt = dayTimestamp
        });
        db.Customers.Add(new Customer { UserId = customerId, VerificationLevel = "BASIC" });
        db.Wallets.Add(new Wallet
        {
            Id = walletId,
            OwnerUserId = customerId,
            WalletType = "CUSTOMER",
            Currency = "EGP",
            AvailableBalance = 1000.00m,
            HeldBalance = 0.00m,
            UpdatedAt = dayTimestamp
        });
        db.Billers.Add(new Biller
        {
            Id = billerId,
            Code = $"RCN_{suffix[..8].ToUpperInvariant()}",
            Name = "Reconciliation Test Biller",
            Protocol = "REST_SYNC",
            EndpointUrl = "http://mock-electroco:8080",
            TimeoutSeconds = 10,
            IsActive = true,
            CreatedAt = dayTimestamp,
            UpdatedAt = dayTimestamp
        });
        db.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Code = $"RSVC_{suffix[..8].ToUpperInvariant()}",
            Name = "Electricity Bill",
            MinAmount = 5m,
            MaxAmount = 10000m,
            IsActive = true,
            CreatedAt = dayTimestamp
        });
        db.Payments.Add(new Payment
        {
            Id = failedPaymentId,
            ReferenceCode = $"PAY-FAIL-{suffix[..6].ToUpperInvariant()}",
            IdempotencyKey = $"idem-fail-{suffix}",
            RequestPayloadHash = suffix,
            CustomerId = customerId,
            WalletId = walletId,
            ServiceId = serviceId,
            BillAmount = 250.00m,
            FeeAmount = 2.50m,
            TotalAmount = 252.50m,
            CommissionAmount = 0m,
            Status = "FAILED",
            BillerReference = failedRef,
            FailureReason = "Simulated refusal",
            CreatedAt = dayTimestamp,
            UpdatedAt = dayTimestamp
        });

        Guid? completed1Id = null;
        string? completed1Ref = null;
        Guid? completed2Id = null;

        if (includeTwoCompletedPayments)
        {
            completed1Id = Guid.NewGuid();
            completed1Ref = $"ELC-OK1-{suffix[..6].ToUpperInvariant()}";
            completed2Id = Guid.NewGuid();

            db.Payments.Add(new Payment
            {
                Id = completed1Id.Value,
                ReferenceCode = $"PAY-OK1-{suffix[..6].ToUpperInvariant()}",
                IdempotencyKey = $"idem-ok1-{suffix}",
                RequestPayloadHash = suffix,
                CustomerId = customerId,
                WalletId = walletId,
                ServiceId = serviceId,
                BillAmount = 150.00m,
                FeeAmount = 2.50m,
                TotalAmount = 152.50m,
                CommissionAmount = 0m,
                Status = "COMPLETED",
                BillerReference = completed1Ref,
                CreatedAt = dayTimestamp,
                UpdatedAt = dayTimestamp
            });

            db.Payments.Add(new Payment
            {
                Id = completed2Id.Value,
                ReferenceCode = $"PAY-OK2-{suffix[..6].ToUpperInvariant()}",
                IdempotencyKey = $"idem-ok2-{suffix}",
                RequestPayloadHash = suffix,
                CustomerId = customerId,
                WalletId = walletId,
                ServiceId = serviceId,
                BillAmount = 95.00m,
                FeeAmount = 2.50m,
                TotalAmount = 97.50m,
                CommissionAmount = 0m,
                Status = "COMPLETED",
                BillerReference = $"ELC-OK2-{suffix[..6].ToUpperInvariant()}",
                CreatedAt = dayTimestamp,
                UpdatedAt = dayTimestamp
            });
        }

        await db.SaveChangesAsync();
        return new ReconciliationFixture(
            billerId,
            walletId,
            failedPaymentId,
            failedRef,
            completed1Id,
            completed1Ref,
            completed2Id);
    }
}
