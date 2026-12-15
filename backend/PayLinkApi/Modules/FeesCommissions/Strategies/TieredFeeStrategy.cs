using PayLinkApi.Modules.FeesCommissions.Entities;

namespace PayLinkApi.Modules.FeesCommissions.Strategies;

// Computes a threshold-based tiered fee (e.g., 2.00 EGP up to 200 EGP and 4.00 EGP above 200 EGP for Internet).
public sealed class TieredFeeStrategy : IFeeCalculationStrategy
{
    public string FeeType => "TIERED";

    public decimal CalculateFee(decimal billAmount, FeeRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        if (billAmount <= 0m)
            throw new ArgumentOutOfRangeException(nameof(billAmount), "Bill amount must be positive.");

        if (!rule.TierThreshold.HasValue || rule.TierThreshold.Value <= 0m ||
            !rule.TierLowFee.HasValue || rule.TierLowFee.Value < 0m ||
            !rule.TierHighFee.HasValue || rule.TierHighFee.Value < 0m)
        {
            throw new InvalidOperationException(
                "Tiered fee rule requires positive TierThreshold and non-negative TierLowFee and TierHighFee.");
        }

        decimal fee = billAmount <= rule.TierThreshold.Value
            ? rule.TierLowFee.Value
            : rule.TierHighFee.Value;

        return Math.Round(fee, 2, MidpointRounding.AwayFromZero);
    }
}
