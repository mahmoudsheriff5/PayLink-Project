using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.PaymentProcessing.DTOs;
using PayLinkApi.Modules.PaymentProcessing.Entities;

namespace PayLinkApi.Modules.PaymentProcessing.Services;

public sealed class RefundRequestService : IRefundRequestService
{
    private static readonly string[] BlockingStatuses =
        ["PENDING_APPROVAL", "APPROVED", "COMPLETED"];

    private readonly PayLinkDbContext _db;
    private readonly IWalletService _walletService;
    private readonly IAuditLogService _auditLog;
    private readonly IPaymentEventPublisher _eventPublisher;

    public RefundRequestService(
        PayLinkDbContext db,
        IWalletService walletService,
        IAuditLogService auditLog,
        IPaymentEventPublisher eventPublisher)
    {
        _db = db;
        _walletService = walletService;
        _auditLog = auditLog;
        _eventPublisher = eventPublisher;
    }

    public async Task<WalletResult<RefundRequestResponseDto>> GetAsync(
        string paymentReferenceCode,
        Guid refundRequestId,
        Guid customerId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(paymentReferenceCode) ||
            refundRequestId == Guid.Empty ||
            customerId == Guid.Empty)
        {
            return Failure("INVALID_INPUT", "A payment reference, refund request, and customer are required.");
        }

        var refundRequest = await _db.RefundRequests
            .AsNoTracking()
            .SingleOrDefaultAsync(
                request => request.Id == refundRequestId,
                cancellationToken);
        if (refundRequest == null)
            return Failure("REFUND_REQUEST_NOT_FOUND", "Refund request does not exist.");

        var payment = await _db.Payments
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.Id == refundRequest.PaymentId,
                cancellationToken);
        if (payment == null ||
            payment.ReferenceCode != paymentReferenceCode.Trim())
        {
            return Failure("REFUND_REQUEST_NOT_FOUND", "Refund request does not exist.");
        }

        if (payment.CustomerId != customerId)
            return Failure("FORBIDDEN", "You cannot view this refund request.");

        return Success(ToResponse(refundRequest, payment, payment.TotalAmount));
    }

    public async Task<WalletResult<RefundRequestResponseDto>> CreateAsync(
        string paymentReferenceCode,
        Guid customerId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(paymentReferenceCode) ||
            customerId == Guid.Empty ||
            string.IsNullOrWhiteSpace(reason) ||
            reason.Trim().Length > 1000)
        {
            return Failure("INVALID_INPUT", "A payment reference and refund reason are required.");
        }

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        var payment = await _db.Payments
            .FromSqlInterpolated(
                $"SELECT * FROM payments WHERE reference_code = {paymentReferenceCode.Trim()} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);

        if (payment == null)
            return Failure("PAYMENT_NOT_FOUND", "Payment does not exist.");

        await _db.Entry(payment).ReloadAsync(cancellationToken);

        if (payment.CustomerId != customerId)
            return Failure("FORBIDDEN", "Only the customer who made the payment can request a refund.");

        if (payment.Status != "COMPLETED")
            return Failure("PAYMENT_NOT_COMPLETED", "Only completed payments can be refunded.");

        bool existingRequest = await _db.RefundRequests.AnyAsync(
            request => request.PaymentId == payment.Id &&
                       BlockingStatuses.Contains(request.Status),
            cancellationToken);
        if (existingRequest)
            return Failure("REFUND_ALREADY_REQUESTED", "A refund request already exists for this payment.");

        var refundRequest = new RefundRequest
        {
            Id = Guid.NewGuid(),
            PaymentId = payment.Id,
            RequestedByUserId = customerId,
            Reason = reason.Trim(),
            Status = "PENDING_APPROVAL",
            CreatedAt = DateTime.UtcNow
        };
        _db.RefundRequests.Add(refundRequest);

        await _auditLog.LogAsync(
            customerId,
            "CUSTOMER",
            "REFUND_REQUESTED",
            "REFUND_REQUEST",
            refundRequest.Id,
            refundRequest.Reason,
            JsonSerializer.Serialize(new
            {
                refundRequest.PaymentId,
                payment.ReferenceCode,
                refundAmount = payment.TotalAmount
            }));

        await transaction.CommitAsync(cancellationToken);
        return Success(ToResponse(refundRequest, payment, payment.TotalAmount));
    }

    public async Task<WalletResult<RefundRequestResponseDto>> ReviewAsync(
        Guid refundRequestId,
        Guid supportEmployeeId,
        bool approve,
        string? reviewReason,
        CancellationToken cancellationToken = default)
    {
        if (refundRequestId == Guid.Empty || supportEmployeeId == Guid.Empty)
            return Failure("INVALID_INPUT", "Refund request and support employee IDs are required.");

        bool supportExists = await _db.SupportEmployees
            .AnyAsync(employee => employee.UserId == supportEmployeeId, cancellationToken);
        if (!supportExists)
            return Failure("SUPPORT_EMPLOYEE_NOT_FOUND", "Support employee does not exist.");

        RefundRequest refundRequest;
        Payment payment;
        await using (var transaction = await _db.Database.BeginTransactionAsync(cancellationToken))
        {
            var foundRequest = await _db.RefundRequests
                .FromSqlInterpolated(
                    $"SELECT * FROM refund_requests WHERE id = {refundRequestId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken);
            if (foundRequest == null)
                return Failure("REFUND_REQUEST_NOT_FOUND", "Refund request does not exist.");

            refundRequest = foundRequest;
            await _db.Entry(refundRequest).ReloadAsync(cancellationToken);
            payment = await _db.Payments
                .AsNoTracking()
                .SingleAsync(item => item.Id == refundRequest.PaymentId, cancellationToken);

            if (refundRequest.Status == "PENDING_APPROVAL")
            {
                refundRequest.ReviewedByUserId = supportEmployeeId;
                refundRequest.ReviewedAt = DateTime.UtcNow;
                refundRequest.Status = approve ? "APPROVED" : "REJECTED";

                await _auditLog.LogAsync(
                    supportEmployeeId,
                    "SUPPORT",
                    approve ? "REFUND_REQUEST_APPROVED" : "REFUND_REQUEST_REJECTED",
                    "REFUND_REQUEST",
                    refundRequest.Id,
                    string.IsNullOrWhiteSpace(reviewReason)
                        ? (approve ? "Refund request approved." : "Refund request rejected.")
                        : reviewReason.Trim(),
                    JsonSerializer.Serialize(new
                    {
                        refundRequest.PaymentId,
                        refundAmount = payment.TotalAmount
                    }));
            }
            else if (refundRequest.Status != "APPROVED" &&
                     !(approve && refundRequest.Status == "COMPLETED"))
            {
                return Failure("INVALID_REFUND_REQUEST_STATE", "Refund request is not pending approval.");
            }

            await transaction.CommitAsync(cancellationToken);
        }

        if (refundRequest.Status == "REJECTED")
            return Success(ToResponse(refundRequest, payment, payment.TotalAmount));

        var creditResult = await _walletService.CreditCompletedPaymentRefundAsync(
            payment.WalletId,
            payment.Id,
            refundRequest.Id,
            payment.TotalAmount);
        if (!creditResult.IsSuccess)
        {
            return Failure(
                creditResult.ErrorCode ?? "REFUND_CREDIT_FAILED",
                creditResult.ErrorMessage ?? "Refund could not be credited.");
        }

        if (refundRequest.Status != "COMPLETED")
        {
            refundRequest.Status = "COMPLETED";
            refundRequest.ReviewedByUserId = supportEmployeeId;
            refundRequest.ReviewedAt ??= DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);

            await _auditLog.LogAsync(
                supportEmployeeId,
                "SUPPORT",
                "REFUND_COMPLETED",
                "REFUND_REQUEST",
                refundRequest.Id,
                "Approved refund credited to the customer wallet.",
                JsonSerializer.Serialize(new
                {
                    refundRequest.PaymentId,
                    refundAmount = payment.TotalAmount
                }));
        }

        await _eventPublisher.PublishRefundCompletedAsync(
            new RefundCompletedEvent(
                refundRequest.Id,
                payment.Id,
                payment.ReferenceCode,
                payment.CustomerId,
                payment.TotalAmount,
                new DateTimeOffset(DateTime.UtcNow, TimeSpan.Zero)),
            cancellationToken);

        return Success(ToResponse(refundRequest, payment, payment.TotalAmount));
    }

    private static RefundRequestResponseDto ToResponse(
        RefundRequest refundRequest,
        Payment payment,
        decimal amount)
        => new(
            refundRequest.Id,
            payment.Id,
            payment.ReferenceCode,
            amount,
            refundRequest.Status,
            refundRequest.Reason,
            new DateTimeOffset(refundRequest.CreatedAt, TimeSpan.Zero),
            refundRequest.ReviewedAt.HasValue
                ? new DateTimeOffset(refundRequest.ReviewedAt.Value, TimeSpan.Zero)
                : null);

    private static WalletResult<RefundRequestResponseDto> Success(RefundRequestResponseDto data)
        => new(true, data, null, null);

    private static WalletResult<RefundRequestResponseDto> Failure(string code, string message)
        => new(false, null, code, message);
}
