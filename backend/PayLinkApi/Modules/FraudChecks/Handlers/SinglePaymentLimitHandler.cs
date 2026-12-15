using Microsoft.EntityFrameworkCore;
using PayLink.Shared.DTOs;

namespace PayLinkApi.Modules.FraudChecks.Handlers;

// Loads the customer's live limits and enforces the per-payment amount range.
public sealed class SinglePaymentLimitHandler : FraudCheckHandler
{
    public override async Task<FraudCheckResult> HandleAsync(FraudCheckContext context)
    {
        var limits = await context.DbContext.SystemLimitConfigs
            .SingleOrDefaultAsync(x => x.VerificationLevel == context.Customer.VerificationLevel);

        if (limits == null)
            return new FraudCheckResult(false, "SYSTEM_LIMIT_CONFIG_NOT_FOUND");

        if (limits.SingleTxMinEgp < 0 || limits.SingleTxMaxEgp <= 0 ||
            limits.SingleTxMinEgp > limits.SingleTxMaxEgp || limits.DailyLimitEgp <= 0 ||
            limits.VelocityMaxCount <= 0 || limits.VelocityWindowSec <= 0 || limits.VelocityBlockMin <= 0)
            return new FraudCheckResult(false, "INVALID_SYSTEM_LIMIT_CONFIG");

        context.Limits = limits;

        if (context.TotalAmount < limits.SingleTxMinEgp)
            return new FraudCheckResult(false, "AMOUNT_BELOW_MINIMUM");

        if (context.TotalAmount > limits.SingleTxMaxEgp)
            return new FraudCheckResult(false, "AMOUNT_ABOVE_MAXIMUM");

        return await base.HandleAsync(context);
    }
}
