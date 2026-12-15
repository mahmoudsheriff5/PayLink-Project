using PayLink.Shared.DTOs;
using PayLinkApi.Modules.PaymentProcessing.DTOs;

namespace PayLinkApi.Modules.PaymentProcessing.Services;

public interface IPaymentQueryService
{
    Task<WalletResult<PaymentDetailsResponseDto>> GetByReferenceAsync(
        string referenceCode,
        Guid requesterId,
        string requesterRole,
        CancellationToken cancellationToken = default);

    Task<WalletResult<DailyPaymentStatsResponseDto>> GetDailyStatsAsync(
        DateOnly date,
        CancellationToken cancellationToken = default);
}
