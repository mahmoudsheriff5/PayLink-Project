using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.FeesCommissions.Services;
using PayLinkApi.Modules.PaymentProcessing.DTOs;
using PayLinkApi.Modules.PaymentProcessing.Entities;
using PayLinkApi.Modules.PaymentProcessing.States;

namespace PayLinkApi.Modules.PaymentProcessing.Services;

public sealed class PaymentOrchestrationService : IPaymentOrchestrationService
{
    private static readonly TimeSpan BillerTimeout = TimeSpan.FromSeconds(10);

    private readonly PayLinkDbContext _db;
    private readonly IBillerCatalog _catalog;
    private readonly IBillerAdapterFactory _adapterFactory;
    private readonly IBillInquiryService _billInquiry;
    private readonly IFraudCheckService _fraudCheck;
    private readonly IWalletService _walletService;
    private readonly IAgentCommissionService _commissionService;
    private readonly IPaymentStateMachine _stateMachine;
    private readonly IAuditLogService _auditLog;
    private readonly IPaymentEventPublisher _eventPublisher;
    private readonly ILogger<PaymentOrchestrationService> _logger;

    public PaymentOrchestrationService(
        PayLinkDbContext db,
        IBillerCatalog catalog,
        IBillerAdapterFactory adapterFactory,
        IBillInquiryService billInquiry,
        IFraudCheckService fraudCheck,
        IWalletService walletService,
        IAgentCommissionService commissionService,
        IPaymentStateMachine stateMachine,
        IAuditLogService auditLog,
        IPaymentEventPublisher eventPublisher,
        ILogger<PaymentOrchestrationService> logger)
    {
        _db = db;
        _catalog = catalog;
        _adapterFactory = adapterFactory;
        _billInquiry = billInquiry;
        _fraudCheck = fraudCheck;
        _walletService = walletService;
        _commissionService = commissionService;
        _stateMachine = stateMachine;
        _auditLog = auditLog;
        _eventPublisher = eventPublisher;
        _logger = logger;
    }

    public async Task<WalletResult<PaymentResponseDto>> PayAsync(
        Guid actorUserId,
        string actorType,
        Guid customerId,
        Guid? agentId,
        Guid serviceId,
        IReadOnlyDictionary<Guid, string> inputValues,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        if (actorUserId == Guid.Empty ||
            customerId == Guid.Empty ||
            serviceId == Guid.Empty ||
            string.IsNullOrWhiteSpace(actorType) ||
            inputValues == null ||
            string.IsNullOrWhiteSpace(idempotencyKey) ||
            idempotencyKey.Trim().Length > 100 ||
            inputValues.Any(value =>
                value.Key == Guid.Empty ||
                value.Value == null ||
                value.Value.Length > 255))
        {
            return Failure("INVALID_INPUT", "Payment information is invalid.");
        }

        actorType = actorType.Trim().ToUpperInvariant();
        if (actorType != "CUSTOMER" && actorType != "AGENT")
            return Failure("FORBIDDEN", "Only customers and agents can initiate payments.");

        if (actorType == "CUSTOMER" &&
            (agentId.HasValue || customerId != actorUserId))
        {
            return Failure("FORBIDDEN", "Customers can only pay their own bills.");
        }

        if (actorType == "AGENT" && agentId != actorUserId)
            return Failure("FORBIDDEN", "Agent identity does not match the authenticated user.");

        string normalizedKey = idempotencyKey.Trim();
        string requestHash = ComputeRequestHash(
            actorUserId,
            customerId,
            agentId,
            serviceId,
            inputValues);

        var existingPayment = await _db.Payments
            .AsNoTracking()
            .SingleOrDefaultAsync(
                payment => payment.IdempotencyKey == normalizedKey,
                cancellationToken);

        if (existingPayment != null)
            return await ResolveExistingPaymentAsync(existingPayment, requestHash, cancellationToken);

        bool customerExists = await _db.Customers
            .AnyAsync(customer => customer.UserId == customerId, cancellationToken);
        if (!customerExists)
            return Failure("CUSTOMER_NOT_FOUND", "Customer does not exist.");

        if (agentId.HasValue)
        {
            bool agentExists = await _db.Agents
                .AnyAsync(agent => agent.UserId == agentId.Value, cancellationToken);
            if (!agentExists)
                return Failure("AGENT_NOT_FOUND", "Agent profile does not exist.");
        }

        var customerWallet = await _db.Wallets
            .AsNoTracking()
            .SingleOrDefaultAsync(
                wallet => wallet.OwnerUserId == customerId && wallet.WalletType == "CUSTOMER",
                cancellationToken);
        if (customerWallet == null)
            return Failure("CUSTOMER_WALLET_NOT_FOUND", "Customer wallet does not exist.");

        var now = DateTime.UtcNow;
        var payment = new Payment
        {
            Id = Guid.NewGuid(),
            ReferenceCode = $"PAY-{Guid.NewGuid():N}",
            IdempotencyKey = normalizedKey,
            RequestPayloadHash = requestHash,
            CustomerId = customerId,
            AgentId = agentId,
            WalletId = customerWallet.Id,
            ServiceId = serviceId,
            Status = "INITIATED",
            CreatedAt = now,
            UpdatedAt = now
        };

        try
        {
            await CreateInitiatedPaymentAsync(
                payment,
                inputValues,
                actorUserId,
                actorType,
                cancellationToken);
        }
        catch (DuplicatePaymentRequestException)
        {
            _db.ChangeTracker.Clear();
            var duplicate = await _db.Payments
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    item => item.IdempotencyKey == normalizedKey,
                    cancellationToken);
            if (duplicate == null)
                throw;

            return await ResolveExistingPaymentAsync(duplicate, requestHash, cancellationToken);
        }
        catch (IdempotencyConflictException ex)
        {
            return Failure(ex.ErrorCode, ex.Message);
        }

        var service = await _catalog.GetServiceAsync(serviceId, cancellationToken);
        if (service == null || !service.IsActive)
        {
            return await RejectPaymentAsync(
                payment,
                actorUserId,
                service == null ? "SERVICE_NOT_FOUND" : "SERVICE_INACTIVE",
                service == null
                    ? "The selected service does not exist."
                    : "The selected service is not active.",
                cancellationToken);
        }

        var inquiryResult = await _billInquiry.InquireAsync(
            serviceId,
            inputValues,
            cancellationToken);
        if (!inquiryResult.IsSuccess || inquiryResult.Data == null)
        {
            return await RejectPaymentAsync(
                payment,
                actorUserId,
                inquiryResult.ErrorCode ?? "BILL_INQUIRY_FAILED",
                inquiryResult.ErrorMessage ?? "The bill could not be verified.",
                cancellationToken);
        }

        payment.BillAmount = inquiryResult.Data.BillAmount;
        payment.FeeAmount = inquiryResult.Data.FeeAmount;
        payment.TotalAmount = inquiryResult.Data.TotalAmount;
        payment.BillerReference = inquiryResult.Data.BillerReference;
        payment.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);

        var fraudResult = await _fraudCheck.EvaluateAsync(customerId, payment.TotalAmount);
        if (!fraudResult.Passed)
        {
            return await RejectPaymentAsync(
                payment,
                actorUserId,
                "FRAUD_CHECK_FAILED",
                fraudResult.Reason ?? "Payment did not pass fraud checks.",
                cancellationToken);
        }

        IBillerAdapter adapter;
        try
        {
            adapter = _adapterFactory.GetAdapter(service.BillerCode);
        }
        catch (KeyNotFoundException ex)
        {
            _logger.LogError(ex, "No biller adapter is configured for {BillerCode}.", service.BillerCode);
            return await RejectPaymentAsync(
                payment,
                actorUserId,
                "BILLER_ADAPTER_NOT_CONFIGURED",
                "The biller integration is unavailable.",
                cancellationToken);
        }

        var holdResult = await _walletService.HoldFundsAsync(
            customerWallet.Id,
            payment.TotalAmount,
            payment.Id,
            $"payment-hold:{payment.Id:N}");
        if (!holdResult.IsSuccess)
        {
            return await RejectPaymentAsync(
                payment,
                actorUserId,
                holdResult.ErrorCode ?? "WALLET_HOLD_FAILED",
                holdResult.ErrorMessage ?? "Wallet funds could not be held.",
                cancellationToken);
        }

        await _stateMachine.TransitionAsync(
            payment.Id,
            PaymentStatus.FundsHeld,
            "Funds held after fraud checks passed.",
            actorUserId,
            cancellationToken);
        await _stateMachine.TransitionAsync(
            payment.Id,
            PaymentStatus.SentToBiller,
            "Payment request sent to biller.",
            actorUserId,
            cancellationToken);

        BillerPaymentResult billerResult;
        using (var timeout = new CancellationTokenSource(BillerTimeout))
        using (var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                   cancellationToken,
                   timeout.Token))
        {
            try
            {
                billerResult = await adapter.PayAsync(
                    new BillerPaymentRequest(
                        payment.Id,
                        payment.ReferenceCode,
                        service.ServiceId,
                        payment.BillAmount,
                        payment.BillerReference,
                        inputValues),
                    linkedCancellation.Token);
            }
            catch (OperationCanceledException)
            {
                return await MarkUnknownAsync(payment, actorUserId, CancellationToken.None);
            }
            catch (HttpRequestException ex)
            {
                _logger.LogWarning(ex, "Biller request failed for payment {PaymentId}.", payment.Id);
                return await MarkUnknownAsync(payment, actorUserId, cancellationToken);
            }
        }

        if (!string.IsNullOrWhiteSpace(billerResult.BillerReference))
        {
            payment.BillerReference = billerResult.BillerReference;
            payment.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);
        }

        return billerResult.Outcome switch
        {
            BillerPaymentOutcome.Confirmed =>
                await CompletePaymentAsync(payment.ReferenceCode, cancellationToken),
            BillerPaymentOutcome.Refused =>
                await FailAndRefundPaymentAsync(
                    payment.ReferenceCode,
                    billerResult.ErrorMessage ?? billerResult.ErrorCode ?? "Biller refused payment.",
                    cancellationToken),
            BillerPaymentOutcome.Accepted =>
                Success(ToResponse(payment)),
            _ => await MarkUnknownAsync(payment, actorUserId, cancellationToken)
        };
    }

    public async Task<WalletResult<PaymentResponseDto>> CompletePaymentAsync(
        string referenceCode,
        CancellationToken cancellationToken = default)
    {
        var payment = await FindPaymentAsync(referenceCode, cancellationToken);
        if (payment == null)
            return Failure("PAYMENT_NOT_FOUND", "Payment does not exist.");

        if (!string.Equals(payment.Status, "COMPLETED", StringComparison.Ordinal))
        {
            if (payment.Status is not ("SENT_TO_BILLER" or "UNKNOWN"))
                return Failure("INVALID_PAYMENT_STATE", "Payment cannot be completed from its current state.");

            try
            {
                await _stateMachine.TransitionAsync(
                    payment.Id,
                    PaymentStatus.Completed,
                    "Biller confirmed payment.",
                    cancellationToken: cancellationToken);
            }
            catch (InvalidPaymentTransitionException)
            {
                var currentStatus = await _db.Payments
                    .AsNoTracking()
                    .Where(item => item.Id == payment.Id)
                    .Select(item => item.Status)
                    .SingleAsync(cancellationToken);
                if (!string.Equals(currentStatus, "COMPLETED", StringComparison.Ordinal))
                    throw;
            }
        }

        await _db.Entry(payment).ReloadAsync(cancellationToken);
        payment.NextRetryAt = null;
        payment.FailureReason = null;

        var settleResult = await _walletService.SettleHoldAsync(payment.Id);
        if (!settleResult.IsSuccess)
            return Failure(settleResult.ErrorCode ?? "SETTLEMENT_FAILED", settleResult.ErrorMessage ?? "Held funds could not be settled.");

        if (payment.FeeAmount > 0m)
        {
            var feeResult = await _walletService.CreditFeeIncomeAsync(payment.Id, payment.FeeAmount);
            if (!feeResult.IsSuccess)
                return Failure(feeResult.ErrorCode ?? "FEE_CREDIT_FAILED", feeResult.ErrorMessage ?? "Fee income could not be credited.");
        }

        var commissionResult = await _commissionService.CreditCommissionForCompletedPaymentAsync(
            payment.Id,
            cancellationToken);
        if (!commissionResult.IsSuccess)
            return Failure(
                commissionResult.ErrorCode ?? "COMMISSION_CREDIT_FAILED",
                commissionResult.ErrorMessage ?? "Agent commission could not be credited.");

        payment.CommissionAmount = commissionResult.Data;
        payment.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);

        await _eventPublisher.PublishPaymentCompletedAsync(
            new PaymentCompletedEvent(
                payment.Id,
                payment.ReferenceCode,
                payment.CustomerId,
                payment.AgentId,
                payment.ServiceId,
                payment.BillAmount,
                payment.FeeAmount,
                payment.TotalAmount,
                payment.CommissionAmount,
                payment.BillerReference,
                new DateTimeOffset(payment.UpdatedAt, TimeSpan.Zero)),
            cancellationToken);

        return Success(ToResponse(payment));
    }

    public async Task<WalletResult<PaymentResponseDto>> FailAndRefundPaymentAsync(
        string referenceCode,
        string reason,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Failure("INVALID_INPUT", "A failure reason is required.");

        var payment = await FindPaymentAsync(referenceCode, cancellationToken);
        if (payment == null)
            return Failure("PAYMENT_NOT_FOUND", "Payment does not exist.");

        if (payment.Status is "SENT_TO_BILLER" or "UNKNOWN")
        {
            await TryTransitionAsync(
                payment,
                PaymentStatus.Failed,
                reason.Trim(),
                cancellationToken);
            payment.FailureReason = reason.Trim();
            payment.UpdatedAt = DateTime.UtcNow;
            payment.NextRetryAt = null;
            await _db.SaveChangesAsync(cancellationToken);
        }
        else if (payment.Status == "FAILED")
        {
            payment.FailureReason ??= reason.Trim();
        }
        else if (payment.Status != "REFUNDED")
        {
            return Failure("INVALID_PAYMENT_STATE", "Payment cannot be failed from its current state.");
        }

        var releaseResult = await _walletService.ReleaseHoldAsync(payment.Id);
        if (!releaseResult.IsSuccess)
            return Failure(releaseResult.ErrorCode ?? "HOLD_RELEASE_FAILED", releaseResult.ErrorMessage ?? "Held funds could not be released.");

        if (payment.Status == "FAILED")
        {
            await TryTransitionAsync(
                payment,
                PaymentStatus.Refunded,
                "Held funds were released after biller refusal.",
                cancellationToken);
        }

        payment.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);

        await _eventPublisher.PublishPaymentFailedAsync(
            new PaymentFailedEvent(
                payment.Id,
                payment.ReferenceCode,
                payment.CustomerId,
                payment.AgentId,
                payment.ServiceId,
                payment.TotalAmount,
                payment.FailureReason ?? reason.Trim(),
                new DateTimeOffset(payment.UpdatedAt, TimeSpan.Zero)),
            cancellationToken);

        return Success(ToResponse(payment));
    }

    private async Task CreateInitiatedPaymentAsync(
        Payment payment,
        IReadOnlyDictionary<Guid, string> inputValues,
        Guid actorUserId,
        string actorType,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
            _db.Payments.Add(payment);
            foreach (var input in inputValues)
            {
                _db.PaymentInputValues.Add(new PaymentInputValue
                {
                    PaymentId = payment.Id,
                    ServiceFieldId = input.Key,
                    FieldValue = input.Value
                });
            }

            _db.PaymentStatusHistory.Add(new PaymentStatusHistory
            {
                PaymentId = payment.Id,
                FromStatus = null,
                ToStatus = "INITIATED",
                Reason = "Payment initiated.",
                ChangedByUserId = actorUserId,
                ChangedAt = payment.CreatedAt
            });

            await _auditLog.LogAsync(
                actorUserId,
                actorType,
                "PAYMENT_INITIATED",
                "PAYMENT",
                payment.Id,
                "Payment initiated.",
                JsonSerializer.Serialize(new
                {
                    payment.ReferenceCode,
                    payment.ServiceId,
                    payment.CustomerId,
                    payment.AgentId,
                    payment.IdempotencyKey
                }));

            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.GetBaseException() is MySqlException { Number: 1062 })
        {
            _db.ChangeTracker.Clear();
            var existing = await _db.Payments
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    item => item.IdempotencyKey == payment.IdempotencyKey,
                    cancellationToken);

            if (existing == null)
                throw;

            var result = ExistingPaymentResult(existing, payment.RequestPayloadHash);
            if (!result.IsSuccess)
                throw new IdempotencyConflictException(
                    result.ErrorCode ?? "IDEMPOTENCY_CONFLICT",
                    result.ErrorMessage ?? "Idempotency key was reused with different payment details.");

            throw new DuplicatePaymentRequestException(existing.Id);
        }
    }

    private async Task<WalletResult<PaymentResponseDto>> RejectPaymentAsync(
        Payment payment,
        Guid actorUserId,
        string code,
        string reason,
        CancellationToken cancellationToken)
    {
        await _stateMachine.TransitionAsync(
            payment.Id,
            PaymentStatus.Rejected,
            reason,
            actorUserId,
            cancellationToken);

        payment.FailureReason = reason;
        payment.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);

        await _auditLog.LogAsync(
            actorUserId,
            payment.AgentId.HasValue ? "AGENT" : "CUSTOMER",
            "PAYMENT_REJECTED",
            "PAYMENT",
            payment.Id,
            reason,
            JsonSerializer.Serialize(new { code }));

        return Success(ToResponse(payment));
    }

    private async Task<WalletResult<PaymentResponseDto>> MarkUnknownAsync(
        Payment payment,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        await TryTransitionAsync(
            payment,
            PaymentStatus.Unknown,
            "Biller response timed out or could not be confirmed.",
            cancellationToken);

        payment.NextRetryAt = DateTime.UtcNow.AddMinutes(1);
        payment.RetryCount = 0;
        payment.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);

        await _auditLog.LogAsync(
            actorUserId,
            payment.AgentId.HasValue ? "AGENT" : "CUSTOMER",
            "PAYMENT_STATUS_UNKNOWN",
            "PAYMENT",
            payment.Id,
            "Biller response timed out or could not be confirmed.",
            null);

        return Success(ToResponse(payment));
    }

    private async Task TryTransitionAsync(
        Payment payment,
        PaymentStatus targetStatus,
        string reason,
        CancellationToken cancellationToken)
    {
        try
        {
            await _stateMachine.TransitionAsync(
                payment.Id,
                targetStatus,
                reason,
                cancellationToken: cancellationToken);
        }
        catch (InvalidPaymentTransitionException)
        {
            var currentStatus = await _db.Payments
                .AsNoTracking()
                .Where(item => item.Id == payment.Id)
                .Select(item => item.Status)
                .SingleAsync(cancellationToken);
            if (!string.Equals(
                currentStatus,
                PaymentStatusStorage.Format(targetStatus),
                StringComparison.Ordinal))
            {
                throw;
            }
        }

        await _db.Entry(payment).ReloadAsync(cancellationToken);
    }

    private Task<Payment?> FindPaymentAsync(
        string referenceCode,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(referenceCode))
            return Task.FromResult<Payment?>(null);

        return _db.Payments.SingleOrDefaultAsync(
            payment => payment.ReferenceCode == referenceCode.Trim(),
            cancellationToken);
    }

    private static WalletResult<PaymentResponseDto> ExistingPaymentResult(
        Payment payment,
        string requestHash)
    {
        if (!string.Equals(payment.RequestPayloadHash, requestHash, StringComparison.OrdinalIgnoreCase))
        {
            return Failure(
                "IDEMPOTENCY_CONFLICT",
                "Idempotency key was reused with different payment details.");
        }

        return Success(ToResponse(payment));
    }

    private async Task<WalletResult<PaymentResponseDto>> ResolveExistingPaymentAsync(
        Payment payment,
        string requestHash,
        CancellationToken cancellationToken)
    {
        var existingResult = ExistingPaymentResult(payment, requestHash);
        if (!existingResult.IsSuccess)
            return existingResult;

        if (payment.Status == "COMPLETED")
            return await CompletePaymentAsync(payment.ReferenceCode, cancellationToken);

        if (payment.Status is "FAILED" or "REFUNDED")
        {
            return await FailAndRefundPaymentAsync(
                payment.ReferenceCode,
                payment.FailureReason ?? "Biller refused payment.",
                cancellationToken);
        }

        return existingResult;
    }

    private static string ComputeRequestHash(
        Guid actorUserId,
        Guid customerId,
        Guid? agentId,
        Guid serviceId,
        IReadOnlyDictionary<Guid, string> inputValues)
    {
        var canonicalRequest = new
        {
            actorUserId,
            customerId,
            agentId,
            serviceId,
            inputValues = inputValues
                .OrderBy(item => item.Key)
                .Select(item => new { serviceFieldId = item.Key, value = item.Value })
                .ToArray()
        };

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonicalRequest)));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static PaymentResponseDto ToResponse(Payment payment)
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

    private static WalletResult<PaymentResponseDto> Success(PaymentResponseDto data)
        => new(true, data, null, null);

    private static WalletResult<PaymentResponseDto> Failure(string code, string message)
        => new(false, null, code, message);
}

public sealed class IdempotencyConflictException : InvalidOperationException
{
    public IdempotencyConflictException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}

public sealed class DuplicatePaymentRequestException : InvalidOperationException
{
    public DuplicatePaymentRequestException(Guid paymentId)
        : base("A payment with this idempotency key already exists.")
    {
        PaymentId = paymentId;
    }

    public Guid PaymentId { get; }
}
