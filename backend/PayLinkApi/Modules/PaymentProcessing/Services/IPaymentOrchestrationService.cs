using PayLink.Shared.DTOs;
using PayLinkApi.Modules.PaymentProcessing.DTOs;

namespace PayLinkApi.Modules.PaymentProcessing.Services;

public interface IPaymentOrchestrationService
{
    Task<WalletResult<PaymentResponseDto>> PayAsync(
        Guid actorUserId,
        string actorType,
        Guid customerId,
        Guid? agentId,
        Guid serviceId,
        IReadOnlyDictionary<Guid, string> inputValues,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<WalletResult<PaymentResponseDto>> CompletePaymentAsync(
        string referenceCode,
        CancellationToken cancellationToken = default);

    Task<WalletResult<PaymentResponseDto>> FailAndRefundPaymentAsync(
        string referenceCode,
        string reason,
        CancellationToken cancellationToken = default);
}
