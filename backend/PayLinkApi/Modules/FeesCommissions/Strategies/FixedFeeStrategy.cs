using PayLinkApi.Modules.FeesCommissions.Entities;

namespace PayLinkApi.Modules.FeesCommissions.Strategies;

// Computes a flat fee (e.g., 2.50 EGP for Electricity & Water).
public sealed class FixedFeeStrategy : IFeeCalculationStrategy
{
    public string FeeType => "FIXED";

    public decimal CalculateFee(decimal billAmount, FeeRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        if (billAmount <= 0m)
            throw new ArgumentOutOfRangeException(nameof(billAmount), "Bill amount must be positive.");

        if (!rule.FixedAmount.HasValue || rule.FixedAmount.Value < 0m)
            throw new InvalidOperationException("Fixed fee rule requires a non-negative FixedAmount.");

        return Math.Round(rule.FixedAmount.Value, 2, MidpointRounding.AwayFromZero);
    }
}
