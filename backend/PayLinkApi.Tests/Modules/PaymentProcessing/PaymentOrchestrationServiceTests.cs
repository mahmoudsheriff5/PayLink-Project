using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.AccountsWallet.Services;
using PayLinkApi.Modules.FeesCommissions.Entities;
using PayLinkApi.Modules.FeesCommissions.Services;
using PayLinkApi.Modules.FeesCommissions.Strategies;
using PayLinkApi.Modules.FraudChecks.Services;
using PayLinkApi.Modules.PaymentProcessing.DTOs;
using PayLinkApi.Modules.PaymentProcessing.Services;
using PayLinkApi.Modules.PaymentProcessing.States;

public sealed class PaymentOrchestrationServiceTests
{
    [Fact]
    public async Task PayAsync_ReplayWithSameKeyDoesNotChargeTwice_AndDifferentPayloadConflicts()
    {
        var fixture = await CreateFixtureAsync(BillerPaymentOutcome.Confirmed);
        await using var db = new PayLinkDbContext(fixture.Options);
        var service = CreateService(db, fixture);
        var requestValues = new Dictionary<Guid, string> { [Guid.NewGuid()] = "meter-123" };
        var key = $"pay-{Guid.NewGuid():N}";

        var first = await PayAsync(service, fixture, key, requestValues);
        var replay = await PayAsync(service, fixture, key, requestValues);
        var conflict = await PayAsync(
            service,
            fixture,
            key,
            new Dictionary<Guid, string> { [Guid.NewGuid()] = "meter-456" });

        Assert.True(first.IsSuccess, first.ErrorMessage);
        Assert.True(replay.IsSuccess, replay.ErrorMessage);
        Assert.Equal(first.Data!.PaymentId, replay.Data!.PaymentId);
        Assert.Equal("COMPLETED", replay.Data.Status);
        Assert.False(conflict.IsSuccess);
        Assert.Equal("IDEMPOTENCY_CONFLICT", conflict.ErrorCode);
        Assert.Equal(1, fixture.Publisher.CompletedCount);

        var wallet = await db.Wallets.AsNoTracking().SingleAsync(item => item.Id == fixture.CustomerWalletId);
        var ledgerEntries = await db.LedgerEntries
            .AsNoTracking()
            .Where(item => item.PaymentId == first.Data.PaymentId)
            .ToListAsync();

        Assert.Equal(397.50m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);
        Assert.Single(ledgerEntries, item => item.EntryType == "CAPTURE");
        var feeEntry = Assert.Single(ledgerEntries, item => item.EntryType == "FEE_INCOME");
        Assert.Equal(2.50m, feeEntry.Amount);
        Assert.Equal(1, await db.Payments.CountAsync(item => item.IdempotencyKey == key));
    }

    [Fact]
    public async Task PayAsync_BillerRefusalReleasesHoldAndRecordsRefundedState()
    {
        var fixture = await CreateFixtureAsync(BillerPaymentOutcome.Refused);
        await using var db = new PayLinkDbContext(fixture.Options);
        var service = CreateService(db, fixture);

        var result = await PayAsync(
            service,
            fixture,
            $"pay-{Guid.NewGuid():N}",
            new Dictionary<Guid, string> { [Guid.NewGuid()] = "meter-123" });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal("REFUNDED", result.Data!.Status);
        Assert.Equal(1, fixture.Publisher.FailedCount);

        var wallet = await db.Wallets.AsNoTracking().SingleAsync(item => item.Id == fixture.CustomerWalletId);
        var history = await db.PaymentStatusHistory
            .AsNoTracking()
            .Where(item => item.PaymentId == result.Data.PaymentId)
            .Select(item => item.ToStatus)
            .ToListAsync();
        var releases = await db.LedgerEntries
            .AsNoTracking()
            .CountAsync(item => item.PaymentId == result.Data.PaymentId && item.EntryType == "RELEASE_HOLD");

        Assert.Equal(500m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);
        Assert.Equal(2, releases);
        Assert.Equal(5, history.Count);
        Assert.Contains("INITIATED", history);
        Assert.Contains("FUNDS_HELD", history);
        Assert.Contains("SENT_TO_BILLER", history);
        Assert.Contains("FAILED", history);
        Assert.Contains("REFUNDED", history);
    }

    private static Task<WalletResult<PaymentResponseDto>> PayAsync(
        IPaymentOrchestrationService service,
        PaymentFixture fixture,
        string idempotencyKey,
        IReadOnlyDictionary<Guid, string> inputValues)
        => service.PayAsync(
            fixture.CustomerId,
            "CUSTOMER",
            fixture.CustomerId,
            null,
            fixture.ServiceId,
            inputValues,
            idempotencyKey);

    private static IPaymentOrchestrationService CreateService(
        PayLinkDbContext db,
        PaymentFixture fixture)
    {
        var walletService = new WalletService(db, new AuditLogService(db));
        var feeCalculator = new FeeCalculatorService(
            db,
            new FeeStrategyResolver(
            [
                new FixedFeeStrategy(),
                new PercentageFeeStrategy(),
                new TieredFeeStrategy()
            ]),
            fixture.Catalog);

        return new PaymentOrchestrationService(
            db,
            fixture.Catalog,
            fixture.AdapterFactory,
            new BillInquiryService(
                fixture.Catalog,
                fixture.AdapterFactory,
                feeCalculator,
                NullLogger<BillInquiryService>.Instance),
            new PassingFraudCheckService(),
            walletService,
            new AgentCommissionService(db, walletService),
            new PaymentStateMachine(db, CreatePaymentStates()),
            new AuditLogService(db),
            fixture.Publisher,
            NullLogger<PaymentOrchestrationService>.Instance);
    }

    private static async Task<PaymentFixture> CreateFixtureAsync(BillerPaymentOutcome outcome)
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
        var customerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var billerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var suffix = Guid.NewGuid().ToString("N");

        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Users.Add(new User
            {
                Id = customerId,
                FullName = "Payment Orchestration Test Customer",
                Phone = $"014{suffix[..8]}",
                Email = $"payment-orchestration-{suffix}@test.local",
                PasswordHash = "test-hash",
                Status = "ACTIVE",
                CreatedAt = now,
                UpdatedAt = now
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
                AvailableBalance = 500m,
                HeldBalance = 0m,
                UpdatedAt = now
            });
            setupDb.FeeRules.Add(new FeeRule
            {
                ServiceId = serviceId,
                FeeType = "FIXED",
                FixedAmount = 2.50m,
                IsActive = true,
                UpdatedAt = now
            });

            await setupDb.SaveChangesAsync();
        }

        var catalog = new TestBillerCatalog(billerId, serviceId);
        var adapter = new TestBillerAdapter(outcome);
        return new PaymentFixture(
            options,
            customerId,
            walletId,
            serviceId,
            catalog,
            new TestBillerAdapterFactory(adapter, catalog.Service.BillerCode),
            new TestPaymentEventPublisher());
    }

    private static IPaymentState[] CreatePaymentStates() =>
    [
        new InitiatedPaymentState(),
        new FundsHeldPaymentState(),
        new SentToBillerPaymentState(),
        new UnknownPaymentState(),
        new FailedPaymentState(),
        new CompletedPaymentState(),
        new RejectedPaymentState(),
        new RefundedPaymentState()
    ];

    private sealed record PaymentFixture(
        DbContextOptions<PayLinkDbContext> Options,
        Guid CustomerId,
        Guid CustomerWalletId,
        Guid ServiceId,
        TestBillerCatalog Catalog,
        TestBillerAdapterFactory AdapterFactory,
        TestPaymentEventPublisher Publisher);

    private sealed class TestBillerCatalog(Guid billerId, Guid serviceId) : IBillerCatalog
    {
        public BillerServiceInfo Service { get; } =
            new(billerId, "TEST", "Test Biller", serviceId, "Test Service", true);

        public Task<Guid?> GetBillerIdAsync(Guid requestedServiceId, CancellationToken cancellationToken = default)
            => Task.FromResult<Guid?>(requestedServiceId == serviceId ? billerId : null);

        public Task<BillerInfo?> GetBillerAsync(Guid requestedBillerId, CancellationToken cancellationToken = default)
            => Task.FromResult<BillerInfo?>(
                requestedBillerId == billerId ? new BillerInfo(billerId, "TEST", "Test Biller", true) : null);

        public Task<BillerServiceInfo?> GetServiceAsync(Guid requestedServiceId, CancellationToken cancellationToken = default)
            => Task.FromResult<BillerServiceInfo?>(requestedServiceId == serviceId ? Service : null);

        public Task<IReadOnlyList<BillerServiceInfo>> GetServicesAsync(
            IReadOnlyCollection<Guid> serviceIds,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<BillerServiceInfo>>(
                serviceIds.Contains(serviceId)
                    ? new[] { Service }
                    : Array.Empty<BillerServiceInfo>());
    }

    private sealed class TestBillerAdapterFactory(
        IBillerAdapter adapter,
        string billerCode) : IBillerAdapterFactory
    {
        public IBillerAdapter GetAdapter(string requestedBillerCode)
            => requestedBillerCode == billerCode
                ? adapter
                : throw new KeyNotFoundException(requestedBillerCode);
    }

    private sealed class TestBillerAdapter(BillerPaymentOutcome outcome) : IBillerAdapter
    {
        public Task<BillerInquiryResult> InquireAsync(
            BillerInquiryRequest request,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new BillerInquiryResult(
                BillerInquiryOutcome.BillDue,
                100m,
                "bill-reference",
                null,
                null));

        public Task<BillerPaymentResult> PayAsync(
            BillerPaymentRequest request,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new BillerPaymentResult(
                outcome,
                "bill-reference",
                outcome == BillerPaymentOutcome.Refused ? "DECLINED" : null,
                outcome == BillerPaymentOutcome.Refused ? "Biller refused payment." : null));

        public Task<BillerPaymentResult> QueryStatusAsync(
            string referenceCode,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new BillerPaymentResult(
                BillerPaymentOutcome.Accepted,
                null,
                null,
                null));
    }

    private sealed class PassingFraudCheckService : IFraudCheckService
    {
        public Task<FraudCheckResult> EvaluateAsync(Guid customerId, decimal totalAmount)
            => Task.FromResult(new FraudCheckResult(true, null));
    }

    private sealed class TestPaymentEventPublisher : IPaymentEventPublisher
    {
        private readonly HashSet<Guid> _completedPaymentIds = [];
        private readonly HashSet<Guid> _failedPaymentIds = [];
        public int CompletedCount => _completedPaymentIds.Count;
        public int FailedCount => _failedPaymentIds.Count;

        public Task PublishPaymentCompletedAsync(
            PaymentCompletedEvent paymentEvent,
            CancellationToken cancellationToken = default)
        {
            _completedPaymentIds.Add(paymentEvent.PaymentId);
            return Task.CompletedTask;
        }

        public Task PublishPaymentFailedAsync(
            PaymentFailedEvent paymentEvent,
            CancellationToken cancellationToken = default)
        {
            _failedPaymentIds.Add(paymentEvent.PaymentId);
            return Task.CompletedTask;
        }

        public Task PublishRefundCompletedAsync(
            RefundCompletedEvent refundEvent,
            CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
}
