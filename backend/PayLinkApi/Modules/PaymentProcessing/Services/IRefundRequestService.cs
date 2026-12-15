using PayLink.Shared.DTOs;
using PayLinkApi.Modules.PaymentProcessing.DTOs;

namespace PayLinkApi.Modules.PaymentProcessing.Services;

public interface IRefundRequestService
{
    Task<WalletResult<RefundRequestResponseDto>> GetAsync(
        string paymentReferenceCode,
        Guid refundRequestId,
        Guid customerId,
        CancellationToken cancellationToken = default);

    Task<WalletResult<RefundRequestResponseDto>> CreateAsync(
        string paymentReferenceCode,
        Guid customerId,
        string reason,
        CancellationToken cancellationToken = default);

    Task<WalletResult<RefundRequestResponseDto>> ReviewAsync(
        Guid refundRequestId,
        Guid supportEmployeeId,
        bool approve,
        string? reviewReason,
        CancellationToken cancellationToken = default);
}
