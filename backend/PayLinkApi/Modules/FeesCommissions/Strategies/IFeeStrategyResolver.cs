namespace PayLinkApi.Modules.FeesCommissions.Strategies;

// Resolves the fee calculation strategy corresponding to a configured FeeRule.FeeType.
public interface IFeeStrategyResolver
{
    IFeeCalculationStrategy Resolve(string feeType);
}
