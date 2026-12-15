using Microsoft.EntityFrameworkCore;
using PayLink.Shared.DTOs;

namespace PayLinkApi.Modules.FraudChecks.Handlers;

// Counts today's captured and still-active held amounts against the live daily limit.
public sealed class DailyLimitHandler : FraudCheckHandler
{
    public override async Task<FraudCheckResult> HandleAsync(FraudCheckContext context)
    {
        var dayStart = context.NowUtc.Date;
        var nextDay = dayStart.AddDays(1);
        var db = context.DbContext;
        var customerId = context.CustomerId;

        var capturedAmount = await db.LedgerEntries
            .Where(entry => entry.Wallet.OwnerUserId == customerId &&
                entry.Wallet.WalletType == "CUSTOMER" && entry.EntryType == "CAPTURE" &&
                entry.BalanceBucket == "HELD" && entry.Amount < 0 &&
                entry.CreatedAt >= dayStart && entry.CreatedAt < nextDay)
            .SumAsync(entry => -entry.Amount);

        var activeHeldAmount = await db.LedgerEntries
            .Where(hold => hold.Wallet.OwnerUserId == customerId &&
                hold.Wallet.WalletType == "CUSTOMER" && hold.EntryType == "HOLD" &&
                hold.BalanceBucket == "HELD" && hold.Amount > 0 && hold.PaymentId != null &&
                hold.CreatedAt >= dayStart && hold.CreatedAt < nextDay &&
                !db.LedgerEntries.Any(outcome => outcome.WalletId == hold.WalletId &&
                    outcome.PaymentId == hold.PaymentId && outcome.BalanceBucket == "HELD" &&
                    (outcome.EntryType == "CAPTURE" || outcome.EntryType == "RELEASE_HOLD")))
            .SumAsync(hold => hold.Amount);

        if (capturedAmount + activeHeldAmount + context.TotalAmount > context.Limits!.DailyLimitEgp)
            return new FraudCheckResult(false, "DAILY_LIMIT_EXCEEDED");

        return await base.HandleAsync(context);
    }
}
