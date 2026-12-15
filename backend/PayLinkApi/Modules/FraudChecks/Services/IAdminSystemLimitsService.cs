using PayLink.Shared.DTOs;
using PayLinkApi.Modules.FraudChecks.DTOs;

namespace PayLinkApi.Modules.FraudChecks.Services;

// Defines the administrator operations for viewing and updating system limits.
public interface IAdminSystemLimitsService
{
    Task<WalletResult<List<SystemLimitConfigDto>>> GetAllAsync(
        Guid adminId);

    Task<WalletResult<SystemLimitConfigDto>> UpdateAsync(
        Guid adminId,
        UpdateSystemLimitsRequest request);
}