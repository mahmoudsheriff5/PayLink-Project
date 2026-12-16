using PayLink.Shared.Interfaces;
using PayLinkApi.Modules.BillerIntegration.Adapters;

namespace PayLinkApi.Modules.BillerIntegration.Factories;

// Resolves biller protocol adapters dynamically by biller code via dependency injection.
public sealed class BillerAdapterFactory : IBillerAdapterFactory
{
    private readonly IReadOnlyDictionary<string, INamedBillerAdapter> _adapters;

    public BillerAdapterFactory(IEnumerable<INamedBillerAdapter> adapters)
    {
        _adapters = adapters.ToDictionary(
            adapter => adapter.BillerCode.Trim().ToUpperInvariant(),
            StringComparer.OrdinalIgnoreCase);
    }

    public IBillerAdapter GetAdapter(string billerCode)
    {
        if (string.IsNullOrWhiteSpace(billerCode))
            throw new KeyNotFoundException("Biller code cannot be empty.");

        if (_adapters.TryGetValue(billerCode.Trim(), out var adapter))
            return adapter;

        throw new KeyNotFoundException($"No biller adapter is registered for code '{billerCode}'.");
    }
}
