using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.BillerIntegration.Options;
using PayLinkApi.Modules.PaymentProcessing.Services;

namespace PayLinkApi.Modules.BillerIntegration.Commands;

// Encapsulates status re-query and bounded retry scheduling (1m, 5m, 15m) for UNKNOWN payments.
public sealed class QueryPaymentStatusCommand : IUnknownPaymentStatusCommand
{
    public const int MaxRetryAttempts = 3;

    private readonly PayLinkDbContext _db;
    private readonly IBillerCatalog _catalog;
    private readonly IBillerAdapterFactory _adapterFactory;
    private readonly IPaymentOrchestrationService _paymentOrchestration;
    private readonly IAuditLogService _auditLog;
    private readonly BillerIntegrationOptions _options;
    private readonly ILogger<QueryPaymentStatusCommand> _logger;

    public QueryPaymentStatusCommand(
        PayLinkDbContext db,
        IBillerCatalog catalog,
        IBillerAdapterFactory adapterFactory,
        IPaymentOrchestrationService paymentOrchestration,
        IAuditLogService auditLog,
        IOptions<BillerIntegrationOptions> options,
        ILogger<QueryPaymentStatusCommand> logger)
    {
        _db = db;
        _catalog = catalog;
        _adapterFactory = adapterFactory;
        _paymentOrchestration = paymentOrchestration;
        _auditLog = auditLog;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<UnknownPaymentRetryOutcome> ExecuteAsync(
        Guid paymentId,
        CancellationToken cancellationToken = default)
    {
        var payment = await _db.Payments
            .SingleOrDefaultAsync(item => item.Id == paymentId, cancellationToken);

        if (payment == null ||
            !string.Equals(payment.Status, "UNKNOWN", StringComparison.Ordinal) ||
            payment.RetryCount >= MaxRetryAttempts)
        {
            return UnknownPaymentRetryOutcome.Skipped;
        }

        var service = await _catalog.GetServiceAsync(payment.ServiceId, cancellationToken);
        if (service == null)
        {
            return await RecordUnresolvedAttemptAsync(
                payment,
                "Service catalog entry was not found during retry.",
                cancellationToken);
        }

        BillerPaymentResult queryResult;
        try
        {
            var adapter = _adapterFactory.GetAdapter(service.BillerCode);
            queryResult = await adapter.QueryStatusAsync(payment.ReferenceCode, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or KeyNotFoundException)
        {
            _logger.LogWarning(
                ex,
                "Status re-query attempt {Attempt} failed for UNKNOWN payment {ReferenceCode}.",
                payment.RetryCount + 1,
                payment.ReferenceCode);

            return await RecordUnresolvedAttemptAsync(
                payment,
                ex.Message,
                cancellationToken);
        }

        if (queryResult.Outcome == BillerPaymentOutcome.Confirmed)
        {
            if (!string.IsNullOrWhiteSpace(queryResult.BillerReference))
            {
                payment.BillerReference = queryResult.BillerReference;
                payment.UpdatedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(cancellationToken);
            }

            var completeResult = await _paymentOrchestration.CompletePaymentAsync(
                payment.ReferenceCode,
                cancellationToken);

            if (!completeResult.IsSuccess)
            {
                _logger.LogWarning(
                    "Could not complete UNKNOWN payment {ReferenceCode} after confirmed status: {Error}",
                    payment.ReferenceCode,
                    completeResult.ErrorMessage);
                return await RecordUnresolvedAttemptAsync(
                    payment,
                    completeResult.ErrorMessage ?? "Completion failed during retry.",
                    cancellationToken);
            }

            return UnknownPaymentRetryOutcome.Completed;
        }

        if (queryResult.Outcome == BillerPaymentOutcome.Refused)
        {
            string reason = queryResult.ErrorMessage ?? queryResult.ErrorCode ?? "Biller confirmed payment failure during status retry.";
            var refundResult = await _paymentOrchestration.FailAndRefundPaymentAsync(
                payment.ReferenceCode,
                reason,
                cancellationToken);

            if (!refundResult.IsSuccess)
            {
                _logger.LogWarning(
                    "Could not fail/refund UNKNOWN payment {ReferenceCode} after refused status: {Error}",
                    payment.ReferenceCode,
                    refundResult.ErrorMessage);
                return await RecordUnresolvedAttemptAsync(
                    payment,
                    refundResult.ErrorMessage ?? "Refund failed during retry.",
                    cancellationToken);
            }

            return UnknownPaymentRetryOutcome.FailedAndRefunded;
        }

        return await RecordUnresolvedAttemptAsync(
            payment,
            queryResult.ErrorMessage ?? "Biller status remains unresolved.",
            cancellationToken);
    }

    private async Task<UnknownPaymentRetryOutcome> RecordUnresolvedAttemptAsync(
        Modules.PaymentProcessing.Entities.Payment payment,
        string note,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        payment.RetryCount += 1;
        payment.UpdatedAt = now;

        if (payment.RetryCount < MaxRetryAttempts)
        {
            int[] schedule = _options.RetryDelaysSeconds is { Length: > 0 }
                ? _options.RetryDelaysSeconds
                : [60, 300, 900];
            int delayIndex = Math.Min(payment.RetryCount, schedule.Length - 1);
            int delaySeconds = Math.Max(1, schedule[delayIndex]);
            payment.NextRetryAt = now.AddSeconds(delaySeconds);

            await _auditLog.LogAsync(
                null,
                "SYSTEM",
                "PAYMENT_RETRY_RESCHEDULED",
                "PAYMENT",
                payment.Id,
                note,
                JsonSerializer.Serialize(new
                {
                    payment.ReferenceCode,
                    payment.RetryCount,
                    payment.NextRetryAt
                }));

            await _db.SaveChangesAsync(cancellationToken);
            return UnknownPaymentRetryOutcome.Rescheduled;
        }

        // After 3 unresolved attempts, leave payment UNKNOWN for reconciliation without auto-refunding.
        payment.NextRetryAt = null;

        await _auditLog.LogAsync(
            null,
            "SYSTEM",
            "PAYMENT_RETRY_EXHAUSTED",
            "PAYMENT",
            payment.Id,
            "Maximum status retry attempts reached; payment left UNKNOWN for reconciliation.",
            JsonSerializer.Serialize(new
            {
                payment.ReferenceCode,
                payment.RetryCount,
                LastNote = note
            }));

        await _db.SaveChangesAsync(cancellationToken);
        return UnknownPaymentRetryOutcome.Exhausted;
    }
}
