using PayLinkApi.Modules.FeesCommissions.Entities;

namespace PayLinkApi.Modules.FeesCommissions.Strategies;

// Defines a strategy for computing a service fee from a configured fee rule.
public interface IFeeCalculationStrategy
{
    string FeeType { get; }

    decimal CalculateFee(decimal billAmount, FeeRule rule);
}
