using PayLink.Shared.DTOs;

namespace PayLinkApi.Modules.FraudChecks.Handlers;

// Rejects disabled accounts and active manual or velocity restrictions.
public sealed class AccountBlockCheckHandler : FraudCheckHandler
{
    public override Task<FraudCheckResult> HandleAsync(FraudCheckContext context)
    {
        if (!string.Equals(context.Customer.User.Status, "ACTIVE", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(new FraudCheckResult(false, "ACCOUNT_BLOCKED"));

        if (!string.IsNullOrWhiteSpace(context.Customer.ManualBlockReason))
            return Task.FromResult(new FraudCheckResult(false, "CUSTOMER_MANUALLY_BLOCKED"));

        if (context.Customer.VelocityBlockedUntil.HasValue &&
            context.Customer.VelocityBlockedUntil.Value > context.NowUtc)
            return Task.FromResult(new FraudCheckResult(false, "VELOCITY_BLOCKED"));

        return base.HandleAsync(context);
    }
}
