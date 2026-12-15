namespace PayLinkApi.Modules.FeesCommissions.Strategies;

// Maps fee rule types to registered IFeeCalculationStrategy implementations.
public sealed class FeeStrategyResolver : IFeeStrategyResolver
{
    private readonly IReadOnlyDictionary<string, IFeeCalculationStrategy> _strategies;

    public FeeStrategyResolver(IEnumerable<IFeeCalculationStrategy> strategies)
    {
        ArgumentNullException.ThrowIfNull(strategies);

        _strategies = strategies.ToDictionary(
            s => s.FeeType.Trim().ToUpperInvariant(),
            s => s,
            StringComparer.OrdinalIgnoreCase);
    }

    public IFeeCalculationStrategy Resolve(string feeType)
    {
        if (string.IsNullOrWhiteSpace(feeType))
            throw new InvalidOperationException("FeeType cannot be empty.");

        string normalized = feeType.Trim().ToUpperInvariant();

        if (_strategies.TryGetValue(normalized, out var strategy))
            return strategy;

        throw new InvalidOperationException($"Unsupported fee type '{feeType}'.");
    }
}
