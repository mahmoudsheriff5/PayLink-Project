using Microsoft.EntityFrameworkCore;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.FeesCommissions.Strategies;

namespace PayLinkApi.Modules.FeesCommissions.Services;

// Calculates service fees using the Strategy Pattern and applies active biller promotions.
public sealed class FeeCalculatorService : IFeeCalculatorService
{
    private readonly PayLinkDbContext _db;
    private readonly IFeeStrategyResolver _strategyResolver;
    private readonly IServiceBillerLookup? _billerLookup;

    public FeeCalculatorService(
        PayLinkDbContext db,
        IFeeStrategyResolver strategyResolver,
        IServiceBillerLookup? billerLookup = null)
    {
        _db = db;
        _strategyResolver = strategyResolver;
        _billerLookup = billerLookup;
    }

    public async Task<FeeResult> CalculateAsync(
        Guid serviceId,
        decimal billAmount,
        DateTime utcNow,
        Guid? billerId = null,
        CancellationToken cancellationToken = default)
    {
        if (serviceId == Guid.Empty)
            throw new ArgumentException("ServiceId cannot be empty.", nameof(serviceId));

        if (billAmount <= 0m)
            throw new ArgumentOutOfRangeException(nameof(billAmount), "Bill amount must be positive.");

        decimal normalizedAmount = Math.Round(billAmount, 2, MidpointRounding.AwayFromZero);

        var rule = await _db.FeeRules
            .AsNoTracking()
            .Where(r => r.ServiceId == serviceId && r.IsActive)
            .OrderByDescending(r => r.UpdatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (rule == null)
            throw new InvalidOperationException($"No active fee rule configured for service '{serviceId}'.");

        var strategy = _strategyResolver.Resolve(rule.FeeType);
        decimal baseFee = strategy.CalculateFee(normalizedAmount, rule);

        Guid? resolvedBillerId = billerId;
        if (!resolvedBillerId.HasValue && _billerLookup != null)
            resolvedBillerId = await _billerLookup.GetBillerIdAsync(serviceId, cancellationToken);

        bool promoApplied = false;
        if (resolvedBillerId.HasValue && resolvedBillerId.Value != Guid.Empty)
        {
            promoApplied = await _db.Promotions
                .AsNoTracking()
                .AnyAsync(p =>
                    p.BillerId == resolvedBillerId.Value &&
                    p.IsActive &&
                    p.StartsAt <= utcNow &&
                    utcNow <= p.EndsAt,
                    cancellationToken);
        }

        decimal finalFee = promoApplied ? 0.00m : baseFee;
        decimal total = Math.Round(normalizedAmount + finalFee, 2, MidpointRounding.AwayFromZero);

        return new FeeResult(finalFee, total, promoApplied);
    }
}
