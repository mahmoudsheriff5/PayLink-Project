using PayLinkApi.Modules.FeesCommissions.Entities;

namespace PayLinkApi.Modules.FeesCommissions.Strategies;

// Computes a percentage fee with an optional minimum floor (e.g., 1.5% with 1.00 EGP minimum for Mobile Top-Up).
public sealed class PercentageFeeStrategy : IFeeCalculationStrategy
{
    public string FeeType => "PERCENTAGE";

    public decimal CalculateFee(decimal billAmount, FeeRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        if (billAmount <= 0m)
            throw new ArgumentOutOfRangeException(nameof(billAmount), "Bill amount must be positive.");

        if (!rule.PercentageRate.HasValue || rule.PercentageRate.Value <= 0m)
            throw new InvalidOperationException("Percentage fee rule requires a positive PercentageRate.");

        if (rule.MinFee.HasValue && rule.MinFee.Value < 0m)
            throw new InvalidOperationException("Percentage fee rule cannot have a negative MinFee.");

        decimal computedFee = Math.Round(
            billAmount * rule.PercentageRate.Value,
            2,
            MidpointRounding.AwayFromZero);

        decimal minFee = rule.MinFee.HasValue
            ? Math.Round(rule.MinFee.Value, 2, MidpointRounding.AwayFromZero)
            : 0m;

        return Math.Max(computedFee, minFee);
    }
}
