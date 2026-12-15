using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.FraudChecks.Entities;

namespace PayLinkApi.Modules.FraudChecks.Handlers;

// Carries the locked customer and shared evaluation data through the fraud chain.
public sealed class FraudCheckContext
{
    public required PayLinkDbContext DbContext { get; init; }
    public required Customer Customer { get; init; }
    public required Guid CustomerId { get; init; }
    public required decimal TotalAmount { get; init; }
    public required DateTime NowUtc { get; init; }
    public SystemLimitConfig? Limits { get; set; }
}

// Each handler either rejects the attempt or passes it to the next rule.
public interface IFraudCheckHandler
{
    IFraudCheckHandler SetNext(IFraudCheckHandler next);
    Task<PayLink.Shared.DTOs.FraudCheckResult> HandleAsync(FraudCheckContext context);
}

public abstract class FraudCheckHandler : IFraudCheckHandler
{
    private IFraudCheckHandler? _next;

    public IFraudCheckHandler SetNext(IFraudCheckHandler next)
    {
        _next = next;
        return next;
    }

    public virtual Task<PayLink.Shared.DTOs.FraudCheckResult> HandleAsync(FraudCheckContext context)
    {
        return _next?.HandleAsync(context)
            ?? Task.FromResult(new PayLink.Shared.DTOs.FraudCheckResult(true, null));
    }
}
