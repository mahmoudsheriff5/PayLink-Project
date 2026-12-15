using Microsoft.EntityFrameworkCore;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Infrastructure;

namespace PayLinkApi.Modules.FeesCommissions.Services;

// Credits an agent's commission wallet once a payment reaches COMPLETED, guarding against duplicates.
public sealed class AgentCommissionService : IAgentCommissionService
{
    private readonly PayLinkDbContext _db;
    private readonly IWalletService _walletService;

    public AgentCommissionService(
        PayLinkDbContext db,
        IWalletService walletService)
    {
        _db = db;
        _walletService = walletService;
    }

    private static WalletResult<decimal> Success(decimal commission)
        => new(true, commission, null, null);

    private static WalletResult<decimal> Failure(string code, string message)
        => new(false, 0m, code, message);

    public decimal CalculateCommission(decimal feeAmount, decimal commissionRate)
    {
        if (feeAmount < 0m)
            throw new ArgumentOutOfRangeException(nameof(feeAmount), "Fee amount cannot be negative.");

        if (commissionRate < 0m || commissionRate > 1m)
            throw new ArgumentOutOfRangeException(nameof(commissionRate), "Commission rate must be between 0 and 1.");

        return Math.Round(feeAmount * commissionRate, 2, MidpointRounding.AwayFromZero);
    }

    public async Task<WalletResult<decimal>> CreditCommissionForCompletedPaymentAsync(
        Guid paymentId,
        CancellationToken cancellationToken = default)
    {
        if (paymentId == Guid.Empty)
            return Failure("INVALID_PAYMENT", "Payment ID cannot be empty.");

        var payment = await _db.Payments
            .SingleOrDefaultAsync(p => p.Id == paymentId, cancellationToken);

        if (payment == null)
            return Failure("PAYMENT_NOT_FOUND", "Payment does not exist.");

        if (!payment.AgentId.HasValue)
            return Success(0.00m);

        if (!string.Equals(payment.Status, "COMPLETED", StringComparison.Ordinal))
        {
            return Failure(
                "PAYMENT_NOT_COMPLETED",
                "Agent commission can only be credited when the payment is COMPLETED.");
        }

        var agent = await _db.Agents
            .AsNoTracking()
            .SingleOrDefaultAsync(a => a.UserId == payment.AgentId.Value, cancellationToken);

        if (agent == null)
            return Failure("AGENT_NOT_FOUND", "Agent profile does not exist.");

        if (agent.CommissionRate < 0m || agent.CommissionRate > 1m)
            return Failure("INVALID_COMMISSION_RATE", "Agent commission rate is invalid.");

        decimal commission = CalculateCommission(payment.FeeAmount, agent.CommissionRate);

        if (commission <= 0m)
        {
            if (payment.CommissionAmount != 0.00m)
            {
                payment.CommissionAmount = 0.00m;
                payment.UpdatedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(cancellationToken);
            }

            return Success(0.00m);
        }

        var agentWallet = await _db.Wallets
            .AsNoTracking()
            .FirstOrDefaultAsync(w =>
                w.OwnerUserId == agent.UserId &&
                (w.WalletType == "AGENT_COMMISSION" || w.WalletType == "AGENT"),
                cancellationToken);

        if (agentWallet == null)
            return Failure("AGENT_WALLET_NOT_FOUND", "Agent commission wallet does not exist.");

        // Guard before calling WalletService so duplicate completion events never credit twice.
        var existingEntry = await _db.LedgerEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(e =>
                e.PaymentId == paymentId &&
                e.EntryType == "AGENT_COMMISSION",
                cancellationToken);

        if (existingEntry != null)
        {
            if (existingEntry.WalletId == agentWallet.Id && existingEntry.Amount == commission)
            {
                if (payment.CommissionAmount != commission)
                {
                    payment.CommissionAmount = commission;
                    payment.UpdatedAt = DateTime.UtcNow;
                    await _db.SaveChangesAsync(cancellationToken);
                }

                return Success(commission);
            }

            return Failure(
                "COMMISSION_CONFLICT",
                "Commission was already credited with different payment details.");
        }

        var creditResult = await _walletService.CreditAgentCommissionAsync(
            agentWallet.Id,
            paymentId,
            commission);

        if (!creditResult.IsSuccess)
        {
            return Failure(
                creditResult.ErrorCode ?? "COMMISSION_CREDIT_FAILED",
                creditResult.ErrorMessage ?? "Failed to credit agent commission.");
        }

        payment.CommissionAmount = commission;
        payment.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);

        return Success(commission);
    }
}
