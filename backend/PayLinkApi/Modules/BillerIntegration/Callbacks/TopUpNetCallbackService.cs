using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PayLink.Shared.Interfaces;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.BillerIntegration.Adapters;
using PayLinkApi.Modules.BillerIntegration.Options;
using PayLinkApi.Modules.PaymentProcessing.Services;

namespace PayLinkApi.Modules.BillerIntegration.Callbacks;

public sealed record TopUpNetCallbackRequest(
    string PaymentReference,
    string? BillerReference,
    string Status,
    string? Reason);

public sealed record TopUpNetCallbackOutcome(
    int StatusCode,
    string Result,
    string? PaymentStatus,
    string? ErrorCode,
    string? ErrorMessage);

public interface ITopUpNetCallbackService
{
    Task<TopUpNetCallbackOutcome> ProcessAsync(
        string rawBody,
        string? signatureHeader,
        CancellationToken cancellationToken = default);
}

// Validates signed TopUpNet callbacks, rejects invalid payloads, and ignores duplicates safely.
public sealed class TopUpNetCallbackService : ITopUpNetCallbackService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly PayLinkDbContext _db;
    private readonly IPaymentOrchestrationService _paymentOrchestration;
    private readonly IAuditLogService _auditLog;
    private readonly BillerEndpointOptions _options;

    public TopUpNetCallbackService(
        PayLinkDbContext db,
        IPaymentOrchestrationService paymentOrchestration,
        IAuditLogService auditLog,
        IOptions<BillerIntegrationOptions> options)
    {
        _db = db;
        _paymentOrchestration = paymentOrchestration;
        _auditLog = auditLog;
        _options = options.Value.TopUpNet;
    }

    public async Task<TopUpNetCallbackOutcome> ProcessAsync(
        string rawBody,
        string? signatureHeader,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawBody) ||
            !BillerInputHelper.FixedTimeVerifyHmacHex(rawBody, signatureHeader, _options.Secret))
        {
            await RecordAuditAsync(
                "CALLBACK_INVALID_SIGNATURE",
                Guid.Empty,
                "TopUpNet callback signature validation failed.",
                new { hasBody = !string.IsNullOrWhiteSpace(rawBody) },
                cancellationToken);

            return new TopUpNetCallbackOutcome(
                StatusCodes.Status401Unauthorized,
                "REJECTED",
                null,
                "INVALID_CALLBACK_SIGNATURE",
                "Callback signature is missing or invalid.");
        }

        TopUpNetCallbackRequest? payload;
        try
        {
            payload = JsonSerializer.Deserialize<TopUpNetCallbackRequest>(rawBody, JsonOptions);
        }
        catch (JsonException)
        {
            payload = null;
        }

        string? normalizedStatus = payload?.Status?.Trim().ToLowerInvariant();
        if (payload == null ||
            string.IsNullOrWhiteSpace(payload.PaymentReference) ||
            normalizedStatus is not ("success" or "failed"))
        {
            await RecordAuditAsync(
                "CALLBACK_INVALID_PAYLOAD",
                Guid.Empty,
                "TopUpNet callback payload is malformed or unsupported.",
                new { rawBody },
                cancellationToken);

            return new TopUpNetCallbackOutcome(
                StatusCodes.Status400BadRequest,
                "REJECTED",
                null,
                "INVALID_CALLBACK_PAYLOAD",
                "Callback payload must contain paymentReference and status ('success' or 'failed').");
        }

        string referenceCode = payload.PaymentReference.Trim();
        var payment = await _db.Payments
            .SingleOrDefaultAsync(item => item.ReferenceCode == referenceCode, cancellationToken);

        if (payment == null)
        {
            await RecordAuditAsync(
                "CALLBACK_UNKNOWN_PAYMENT",
                Guid.Empty,
                "TopUpNet callback referenced an unknown payment.",
                new { referenceCode, normalizedStatus },
                cancellationToken);

            return new TopUpNetCallbackOutcome(
                StatusCodes.Status404NotFound,
                "REJECTED",
                null,
                "PAYMENT_NOT_FOUND",
                "No payment matches the supplied reference code.");
        }

        if (payment.Status is "COMPLETED" or "FAILED" or "REFUNDED" or "REJECTED")
        {
            await RecordAuditAsync(
                "CALLBACK_DUPLICATE_IGNORED",
                payment.Id,
                "Duplicate TopUpNet callback ignored for already-finalized payment.",
                new { referenceCode, currentStatus = payment.Status, callbackStatus = normalizedStatus },
                cancellationToken);

            return new TopUpNetCallbackOutcome(
                StatusCodes.Status200OK,
                "IGNORED_DUPLICATE",
                payment.Status,
                null,
                null);
        }

        if (payment.Status is not ("SENT_TO_BILLER" or "UNKNOWN"))
        {
            await RecordAuditAsync(
                "CALLBACK_INVALID_STATE",
                payment.Id,
                "TopUpNet callback received while payment is not awaiting biller confirmation.",
                new { referenceCode, currentStatus = payment.Status },
                cancellationToken);

            return new TopUpNetCallbackOutcome(
                StatusCodes.Status409Conflict,
                "REJECTED",
                payment.Status,
                "INVALID_PAYMENT_STATE",
                "Payment is not awaiting callback settlement.");
        }

        if (!string.IsNullOrWhiteSpace(payload.BillerReference))
        {
            payment.BillerReference = payload.BillerReference.Trim();
            payment.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);
        }

        var outcome = normalizedStatus == "success"
            ? await _paymentOrchestration.CompletePaymentAsync(payment.ReferenceCode, cancellationToken)
            : await _paymentOrchestration.FailAndRefundPaymentAsync(
                payment.ReferenceCode,
                string.IsNullOrWhiteSpace(payload.Reason)
                    ? "TopUpNet asynchronous callback reported failure."
                    : payload.Reason.Trim(),
                cancellationToken);

        if (!outcome.IsSuccess)
        {
            return new TopUpNetCallbackOutcome(
                StatusCodes.Status500InternalServerError,
                "FAILED",
                payment.Status,
                outcome.ErrorCode,
                outcome.ErrorMessage);
        }

        await RecordAuditAsync(
            "CALLBACK_PROCESSED",
            payment.Id,
            "TopUpNet callback processed successfully.",
            new { referenceCode, callbackStatus = normalizedStatus, finalStatus = outcome.Data!.Status },
            cancellationToken);

        return new TopUpNetCallbackOutcome(
            StatusCodes.Status200OK,
            "PROCESSED",
            outcome.Data!.Status,
            null,
            null);
    }

    private async Task RecordAuditAsync(
        string action,
        Guid entityId,
        string reason,
        object metadata,
        CancellationToken cancellationToken)
    {
        await _auditLog.LogAsync(
            null,
            "SYSTEM",
            action,
            "PAYMENT",
            entityId == Guid.Empty ? Guid.NewGuid() : entityId,
            reason,
            JsonSerializer.Serialize(metadata));
        await _db.SaveChangesAsync(cancellationToken);
    }
}
