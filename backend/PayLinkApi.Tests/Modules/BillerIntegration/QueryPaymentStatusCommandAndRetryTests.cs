using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.AccountsWallet.Services;
using PayLinkApi.Modules.BillerCatalog.Entities;
using PayLinkApi.Modules.BillerCatalog.Services;
using PayLinkApi.Modules.BillerIntegration.Commands;
using PayLinkApi.Modules.BillerIntegration.Options;
using PayLinkApi.Modules.FeesCommissions.Entities;
using PayLinkApi.Modules.FeesCommissions.Services;
using PayLinkApi.Modules.FeesCommissions.Strategies;
using PayLinkApi.Modules.PaymentProcessing.DTOs;
using PayLinkApi.Modules.PaymentProcessing.Entities;
using PayLinkApi.Modules.PaymentProcessing.Services;
using PayLinkApi.Modules.PaymentProcessing.States;

namespace PayLinkApi.Tests.Modules.BillerIntegration;

public sealed class QueryPaymentStatusCommandAndRetryTests
{
    [Fact]
    public async Task ExecuteAsync_ConfirmedOnRetry_CompletesPayment()
    {
        await using var db = CreateInMemoryDb();
        var (payment, serviceInfo) = await SeedUnknownPaymentAsync(db);
        var orchestration = new TrackingOrchestrationService(db);
        var command = CreateCommand(
            db,
            serviceInfo,
            new StubAdapter(new BillerPaymentResult(BillerPaymentOutcome.Confirmed, "ELC-RETRY-1", null, null)),
            orchestration,
            new BillerIntegrationOptions());

        var outcome = await command.ExecuteAsync(payment.Id);

        Assert.Equal(UnknownPaymentRetryOutcome.Completed, outcome);
        Assert.Equal(1, orchestration.CompleteCalls);
        Assert.Equal("COMPLETED", payment.Status);
        Assert.Equal("ELC-RETRY-1", payment.BillerReference);
    }

    [Fact]
    public async Task ExecuteAsync_RefusedOnRetry_FailsAndRefundsPayment()
    {
        await using var db = CreateInMemoryDb();
        var (payment, serviceInfo) = await SeedUnknownPaymentAsync(db);
        var orchestration = new TrackingOrchestrationService(db);
        var command = CreateCommand(
            db,
            serviceInfo,
            new StubAdapter(new BillerPaymentResult(BillerPaymentOutcome.Refused, null, "DECLINED", "Biller refused.")),
            orchestration,
            new BillerIntegrationOptions());

        var outcome = await command.ExecuteAsync(payment.Id);

        Assert.Equal(UnknownPaymentRetryOutcome.FailedAndRefunded, outcome);
        Assert.Equal(1, orchestration.FailCalls);
        Assert.Equal("REFUNDED", payment.Status);
    }

    [Fact]
    public async Task ExecuteAsync_UnresolvedRetries_Follow1m5m15mScheduleAndNeverAutoRefundAfter3Attempts()
    {
        await using var db = CreateInMemoryDb();
        var (payment, serviceInfo) = await SeedUnknownPaymentAsync(db);
        var orchestration = new TrackingOrchestrationService(db);
        var options = new BillerIntegrationOptions { RetryDelaysSeconds = [60, 300, 900] };
        var command = CreateCommand(
            db,
            serviceInfo,
            new StubAdapter(new BillerPaymentResult(BillerPaymentOutcome.Accepted, null, null, "Still pending.")),
            orchestration,
            options);

        // Attempt 1 -> RetryCount = 1, NextRetryAt ~ +5 minutes (300s)
        var t1Before = DateTime.UtcNow;
        var first = await command.ExecuteAsync(payment.Id);
        Assert.Equal(UnknownPaymentRetryOutcome.Rescheduled, first);
        Assert.Equal(1, payment.RetryCount);
        Assert.NotNull(payment.NextRetryAt);
        Assert.InRange((payment.NextRetryAt!.Value - t1Before).TotalSeconds, 295, 310);
        Assert.Equal("UNKNOWN", payment.Status);

        // Attempt 2 -> RetryCount = 2, NextRetryAt ~ +15 minutes (900s)
        var t2Before = DateTime.UtcNow;
        var second = await command.ExecuteAsync(payment.Id);
        Assert.Equal(UnknownPaymentRetryOutcome.Rescheduled, second);
        Assert.Equal(2, payment.RetryCount);
        Assert.NotNull(payment.NextRetryAt);
        Assert.InRange((payment.NextRetryAt!.Value - t2Before).TotalSeconds, 895, 910);
        Assert.Equal("UNKNOWN", payment.Status);

        // Attempt 3 -> RetryCount = 3, NextRetryAt = null, stays UNKNOWN for reconciliation
        var third = await command.ExecuteAsync(payment.Id);
        Assert.Equal(UnknownPaymentRetryOutcome.Exhausted, third);
        Assert.Equal(3, payment.RetryCount);
        Assert.Null(payment.NextRetryAt);
        Assert.Equal("UNKNOWN", payment.Status);
        Assert.Equal(0, orchestration.CompleteCalls);
        Assert.Equal(0, orchestration.FailCalls);
        Assert.Contains(db.AuditLogs, a => a.Action == "PAYMENT_RETRY_EXHAUSTED" && a.EntityId == payment.Id);

        // Attempt 4 -> Skipped
        var fourth = await command.ExecuteAsync(payment.Id);
        Assert.Equal(UnknownPaymentRetryOutcome.Skipped, fourth);
    }

    [Fact]
    public async Task HardCase2_TimeoutDuringPaymentOrchestration_MarksUnknownHoldsFundsAndSchedulesRetry()
    {
        await using var db = CreateInMemoryDb();
        var now = DateTime.UtcNow;
        var customerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var fieldId = Guid.NewGuid();

        db.Users.Add(new User
        {
            Id = customerId,
            FullName = "Timeout Test Customer",
            Phone = "01055556666",
            Email = "timeout-customer@test.local",
            PasswordHash = "hash",
            Status = "ACTIVE",
            CreatedAt = now,
            UpdatedAt = now
        });
        db.Customers.Add(new Customer { UserId = customerId, VerificationLevel = "BASIC" });
        db.Wallets.Add(new Wallet
        {
            Id = walletId,
            OwnerUserId = customerId,
            WalletType = "CUSTOMER",
            Currency = "EGP",
            AvailableBalance = 500m,
            HeldBalance = 0m,
            UpdatedAt = now
        });
        db.Billers.Add(new Biller
        {
            Id = billerId,
            Code = "ELECTROCO",
            Name = "ElectroCo",
            Protocol = "REST_SYNC",
            EndpointUrl = "http://mock-electroco:8080",
            TimeoutSeconds = 10,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        });
        db.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Code = "ELEC_BILL",
            Name = "Electricity Bill",
            MinAmount = 5m,
            MaxAmount = 10000m,
            IsActive = true,
            CreatedAt = now
        });
        db.BillerServiceFields.Add(new BillerServiceField
        {
            Id = fieldId,
            ServiceId = serviceId,
            FieldKey = "meter_number",
            DisplayLabel = "Meter Number",
            DataType = "STRING",
            IsRequired = true,
            DisplayOrder = 1
        });
        db.FeeRules.Add(new FeeRule
        {
            Id = Guid.NewGuid(),
            ServiceId = serviceId,
            FeeType = "FIXED",
            FixedAmount = 2.50m,
            IsActive = true,
            UpdatedAt = now
        });
        await db.SaveChangesAsync();

        var auditLog = new AuditLogService(db);
        var catalog = new BillerCatalogService(db, auditLog);
        var adapterFactory = new SingleAdapterFactory("ELECTROCO", new TimeoutOnPayAdapter());
        var feeCalculator = new FeeCalculatorService(
            db,
            new FeeStrategyResolver([new FixedFeeStrategy(), new PercentageFeeStrategy(), new TieredFeeStrategy()]),
            catalog);
        var walletService = new InMemoryHoldWalletService(db);
        var stateMachine = new InMemoryPaymentStateMachine(db,
        [
            new InitiatedPaymentState(),
            new FundsHeldPaymentState(),
            new SentToBillerPaymentState(),
            new UnknownPaymentState(),
            new FailedPaymentState(),
            new CompletedPaymentState(),
            new RejectedPaymentState(),
            new RefundedPaymentState()
        ]);

        var orchestration = new PaymentOrchestrationService(
            db,
            catalog,
            adapterFactory,
            new BillInquiryService(catalog, adapterFactory, feeCalculator, NullLogger<BillInquiryService>.Instance),
            new PassingFraudCheck(),
            walletService,
            new AgentCommissionService(db, walletService),
            stateMachine,
            auditLog,
            new NoOpEventPublisher(),
            NullLogger<PaymentOrchestrationService>.Instance);

        var result = await orchestration.PayAsync(
            customerId,
            "CUSTOMER",
            customerId,
            null,
            serviceId,
            new Dictionary<Guid, string> { [fieldId] = "MTR-TIMEOUT-1" },
            $"hc2-{Guid.NewGuid():N}");

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal("UNKNOWN", result.Data!.Status);

        var savedPayment = await db.Payments.SingleAsync(p => p.Id == result.Data.PaymentId);
        Assert.Equal(0, savedPayment.RetryCount);
        Assert.NotNull(savedPayment.NextRetryAt);

        var wallet = await db.Wallets.SingleAsync(w => w.Id == walletId);
        Assert.Equal(397.50m, wallet.AvailableBalance);
        Assert.Equal(102.50m, wallet.HeldBalance);
    }

    private static PayLinkDbContext CreateInMemoryDb()
    {
        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase($"retry-cmd-{Guid.NewGuid():N}")
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        return new PayLinkDbContext(options);
    }

    private static async Task<(Payment Payment, BillerServiceInfo ServiceInfo)> SeedUnknownPaymentAsync(PayLinkDbContext db)
    {
        var now = DateTime.UtcNow;
        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var payment = new Payment
        {
            Id = Guid.NewGuid(),
            ReferenceCode = $"PAY-UNK-{Guid.NewGuid():N}"[..18],
            IdempotencyKey = $"idem-{Guid.NewGuid():N}",
            RequestPayloadHash = "hash",
            CustomerId = Guid.NewGuid(),
            WalletId = Guid.NewGuid(),
            ServiceId = serviceId,
            BillAmount = 100m,
            FeeAmount = 2.50m,
            TotalAmount = 102.50m,
            Status = "UNKNOWN",
            RetryCount = 0,
            NextRetryAt = now.AddMinutes(-1),
            CreatedAt = now,
            UpdatedAt = now
        };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        var serviceInfo = new BillerServiceInfo(billerId, "ELECTROCO", "ElectroCo", serviceId, "Electricity", true);
        return (payment, serviceInfo);
    }

    private static QueryPaymentStatusCommand CreateCommand(
        PayLinkDbContext db,
        BillerServiceInfo serviceInfo,
        IBillerAdapter adapter,
        IPaymentOrchestrationService orchestration,
        BillerIntegrationOptions options)
        => new(
            db,
            new SingleServiceCatalog(serviceInfo),
            new SingleAdapterFactory(serviceInfo.BillerCode, adapter),
            orchestration,
            new AuditLogService(db),
            Microsoft.Extensions.Options.Options.Create(options),
            NullLogger<QueryPaymentStatusCommand>.Instance);

    private sealed class SingleServiceCatalog(BillerServiceInfo service) : IBillerCatalog
    {
        public Task<Guid?> GetBillerIdAsync(Guid serviceId, CancellationToken cancellationToken = default)
            => Task.FromResult<Guid?>(serviceId == service.ServiceId ? service.BillerId : null);

        public Task<BillerInfo?> GetBillerAsync(Guid billerId, CancellationToken cancellationToken = default)
            => Task.FromResult<BillerInfo?>(
                billerId == service.BillerId ? new BillerInfo(service.BillerId, service.BillerCode, service.BillerName, true) : null);

        public Task<BillerServiceInfo?> GetServiceAsync(Guid serviceId, CancellationToken cancellationToken = default)
            => Task.FromResult<BillerServiceInfo?>(serviceId == service.ServiceId ? service : null);

        public Task<IReadOnlyList<BillerServiceInfo>> GetServicesAsync(
            IReadOnlyCollection<Guid> serviceIds,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<BillerServiceInfo>>(
                serviceIds.Contains(service.ServiceId) ? [service] : Array.Empty<BillerServiceInfo>());
    }

    private sealed class SingleAdapterFactory(string billerCode, IBillerAdapter adapter) : IBillerAdapterFactory
    {
        public IBillerAdapter GetAdapter(string code)
            => string.Equals(code, billerCode, StringComparison.OrdinalIgnoreCase)
                ? adapter
                : throw new KeyNotFoundException(code);
    }

    private sealed class StubAdapter(BillerPaymentResult statusResult) : IBillerAdapter
    {
        public Task<BillerInquiryResult> InquireAsync(BillerInquiryRequest request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<BillerPaymentResult> PayAsync(BillerPaymentRequest request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<BillerPaymentResult> QueryStatusAsync(string referenceCode, CancellationToken cancellationToken = default)
            => Task.FromResult(statusResult);
    }

    private sealed class TimeoutOnPayAdapter : IBillerAdapter
    {
        public Task<BillerInquiryResult> InquireAsync(BillerInquiryRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new BillerInquiryResult(BillerInquiryOutcome.BillDue, 100m, "ELC-REF-1", null, null));

        public Task<BillerPaymentResult> PayAsync(BillerPaymentRequest request, CancellationToken cancellationToken = default)
            => throw new OperationCanceledException("Simulated 12s timeout exceeding 10s limit.");

        public Task<BillerPaymentResult> QueryStatusAsync(string referenceCode, CancellationToken cancellationToken = default)
            => Task.FromResult(new BillerPaymentResult(BillerPaymentOutcome.Accepted, null, null, null));
    }

    private sealed class PassingFraudCheck : IFraudCheckService
    {
        public Task<FraudCheckResult> EvaluateAsync(Guid customerId, decimal totalAmount)
            => Task.FromResult(new FraudCheckResult(true, null));
    }

    private sealed class InMemoryPaymentStateMachine(
        PayLinkDbContext db,
        IEnumerable<IPaymentState> states) : IPaymentStateMachine
    {
        private readonly IReadOnlyDictionary<PaymentStatus, IPaymentState> _states = states.ToDictionary(s => s.Status);

        public async Task TransitionAsync(
            Guid paymentId,
            PaymentStatus targetStatus,
            string? reason = null,
            Guid? changedByUserId = null,
            CancellationToken cancellationToken = default)
        {
            var payment = await db.Payments.SingleAsync(p => p.Id == paymentId, cancellationToken);
            if (!PaymentStatusStorage.TryParse(payment.Status, out var currentStatus) ||
                !_states.TryGetValue(currentStatus, out var currentState) ||
                !currentState.CanTransitionTo(targetStatus))
            {
                throw new InvalidPaymentTransitionException(payment.Status, PaymentStatusStorage.Format(targetStatus));
            }

            var changedAt = DateTime.UtcNow;
            payment.Status = PaymentStatusStorage.Format(targetStatus);
            payment.UpdatedAt = changedAt;
            db.PaymentStatusHistory.Add(new PaymentStatusHistory
            {
                PaymentId = payment.Id,
                FromStatus = PaymentStatusStorage.Format(currentStatus),
                ToStatus = payment.Status,
                Reason = reason,
                ChangedByUserId = changedByUserId,
                ChangedAt = changedAt
            });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private sealed class InMemoryHoldWalletService(PayLinkDbContext db) : IWalletService
    {
        public Task<WalletResult<Guid>> WithdrawFundsAsync(
            Guid walletId,
            decimal amount,
            string idempotencyKey)
            => throw new NotSupportedException();

        public async Task<WalletResult<Guid>> HoldFundsAsync(
            Guid walletId,
            decimal amount,
            Guid paymentId,
            string idempotencyKey)
        {
            var wallet = await db.Wallets.SingleAsync(w => w.Id == walletId);
            wallet.AvailableBalance -= amount;
            wallet.HeldBalance += amount;
            await db.SaveChangesAsync();
            return new WalletResult<Guid>(true, Guid.NewGuid(), null, null);
        }

        public Task<WalletResult<bool>> ReleaseHoldAsync(Guid paymentId) => throw new NotSupportedException();
        public Task<WalletResult<bool>> SettleHoldAsync(Guid paymentId) => throw new NotSupportedException();
        public Task<WalletResult<bool>> CreditFeeIncomeAsync(Guid paymentId, decimal feeAmount) => throw new NotSupportedException();
        public Task<WalletResult<bool>> CreditAgentCommissionAsync(Guid agentWalletId, Guid paymentId, decimal commissionAmount) => throw new NotSupportedException();
        public Task<WalletResult<bool>> CreditCompletedPaymentRefundAsync(Guid walletId, Guid paymentId, Guid refundRequestId, decimal refundAmount) => throw new NotSupportedException();
        public Task<WalletResult<WalletBalanceDto>> GetBalanceAsync(Guid walletId) => throw new NotSupportedException();
    }

    private sealed class NoOpEventPublisher : IPaymentEventPublisher
    {
        public Task PublishPaymentCompletedAsync(PaymentCompletedEvent paymentEvent, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task PublishPaymentFailedAsync(PaymentFailedEvent paymentEvent, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task PublishRefundCompletedAsync(RefundCompletedEvent refundEvent, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class TrackingOrchestrationService(PayLinkDbContext db) : IPaymentOrchestrationService
    {
        public int CompleteCalls { get; private set; }
        public int FailCalls { get; private set; }

        public Task<WalletResult<PaymentResponseDto>> PayAsync(
            Guid actorUserId,
            string actorType,
            Guid customerId,
            Guid? agentId,
            Guid serviceId,
            IReadOnlyDictionary<Guid, string> inputValues,
            string idempotencyKey,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public async Task<WalletResult<PaymentResponseDto>> CompletePaymentAsync(
            string referenceCode,
            CancellationToken cancellationToken = default)
        {
            CompleteCalls++;
            var payment = await db.Payments.SingleAsync(p => p.ReferenceCode == referenceCode, cancellationToken);
            payment.Status = "COMPLETED";
            payment.NextRetryAt = null;
            await db.SaveChangesAsync(cancellationToken);
            return new WalletResult<PaymentResponseDto>(true, ToDto(payment), null, null);
        }

        public async Task<WalletResult<PaymentResponseDto>> FailAndRefundPaymentAsync(
            string referenceCode,
            string reason,
            CancellationToken cancellationToken = default)
        {
            FailCalls++;
            var payment = await db.Payments.SingleAsync(p => p.ReferenceCode == referenceCode, cancellationToken);
            payment.Status = "REFUNDED";
            payment.FailureReason = reason;
            payment.NextRetryAt = null;
            await db.SaveChangesAsync(cancellationToken);
            return new WalletResult<PaymentResponseDto>(true, ToDto(payment), null, null);
        }

        private static PaymentResponseDto ToDto(Payment payment)
            => new(
                payment.Id,
                payment.ReferenceCode,
                payment.Status,
                payment.BillAmount,
                payment.FeeAmount,
                payment.TotalAmount,
                payment.CommissionAmount,
                payment.FailureReason,
                payment.BillerReference,
                new DateTimeOffset(payment.CreatedAt, TimeSpan.Zero),
                new DateTimeOffset(payment.UpdatedAt, TimeSpan.Zero));
    }
}
