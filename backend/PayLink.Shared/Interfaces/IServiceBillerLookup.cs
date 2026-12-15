namespace PayLink.Shared.Interfaces;

// Resolves the owning biller ID for a biller service so promotions can be checked by biller.
public interface IServiceBillerLookup
{
    Task<Guid?> GetBillerIdAsync(
        Guid serviceId,
        CancellationToken cancellationToken = default);
}
