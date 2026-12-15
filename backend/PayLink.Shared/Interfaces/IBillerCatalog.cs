using PayLink.Shared.DTOs;

namespace PayLink.Shared.Interfaces;

///Provides active biller-service validation and service-to-biller mappings.
public interface IBillerCatalog : IServiceBillerLookup
{
    Task<BillerInfo?> GetBillerAsync(
        Guid billerId,
        CancellationToken cancellationToken = default);

    //Returns the service and owning biller, or null when the service is unknown.
    Task<BillerServiceInfo?> GetServiceAsync(
        Guid serviceId,
        CancellationToken cancellationToken = default);

    
    /// Returns catalog entries for the supplied service IDs, including inactive services
    /// needed for historical reports. Unknown IDs are omitted.
    
    Task<IReadOnlyList<BillerServiceInfo>> GetServicesAsync(
        IReadOnlyCollection<Guid> serviceIds,
        CancellationToken cancellationToken = default);
}
