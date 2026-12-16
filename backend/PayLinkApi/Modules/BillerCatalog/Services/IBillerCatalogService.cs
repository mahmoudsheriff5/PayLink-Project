using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Modules.BillerCatalog.DTOs;

namespace PayLinkApi.Modules.BillerCatalog.Services;

// Exposes customer catalog queries and audited admin catalog management operations.
public interface IBillerCatalogService : IBillerCatalog
{
    Task<IReadOnlyList<BillerSummaryDto>> GetActiveBillersAsync(
        CancellationToken cancellationToken = default);

    Task<WalletResult<IReadOnlyList<BillerServiceDetailDto>>> GetActiveServicesByBillerAsync(
        Guid billerId,
        CancellationToken cancellationToken = default);

    Task<WalletResult<BillerDetailDto>> CreateBillerAsync(
        Guid adminId,
        CreateBillerRequestDto request,
        CancellationToken cancellationToken = default);

    Task<WalletResult<BillerDetailDto>> UpdateBillerAsync(
        Guid adminId,
        Guid billerId,
        UpdateBillerRequestDto request,
        CancellationToken cancellationToken = default);

    Task<WalletResult<BillerDetailDto>> DisableBillerAsync(
        Guid adminId,
        Guid billerId,
        DisableBillerRequestDto? request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<Guid, string>> GetFieldKeysByServiceAsync(
        Guid serviceId,
        CancellationToken cancellationToken = default);
}
