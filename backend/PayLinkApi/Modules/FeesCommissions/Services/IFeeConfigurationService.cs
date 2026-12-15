using PayLink.Shared.DTOs;
using PayLinkApi.Modules.FeesCommissions.DTOs;

namespace PayLinkApi.Modules.FeesCommissions.Services;

public interface IFeeConfigurationService
{
    Task<WalletResult<PromotionResponseDto>> GetPromotionAsync(
        Guid adminId,
        Guid promotionId,
        CancellationToken cancellationToken = default);

    Task<WalletResult<FeeRuleResponseDto>> UpdateFeeRuleAsync(
        Guid adminId,
        Guid serviceId,
        UpdateFeeRuleRequestDto request,
        CancellationToken cancellationToken = default);

    Task<WalletResult<PromotionResponseDto>> CreatePromotionAsync(
        Guid adminId,
        CreatePromotionRequestDto request,
        CancellationToken cancellationToken = default);
}
