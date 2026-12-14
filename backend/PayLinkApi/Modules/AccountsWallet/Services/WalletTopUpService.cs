using PayLink.Shared.Interfaces;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLink.Shared.DTOs;

namespace PayLinkApi.Modules.AccountsWallet.Services;

// Processes card and agent-cash top-ups with idempotency, manual-block checks, and atomic ledger updates.
public class WalletTopUpService : IWalletTopUpService
{
    private readonly PayLinkDbContext _db;
    private readonly IAuditLogService _auditLog;

    public WalletTopUpService(
        PayLinkDbContext db,
        IAuditLogService? auditLog = null)
    {
        _db = db;
        _auditLog = auditLog ?? new AuditLogService(db);
    }

    private static WalletResult<Guid> Success(Guid id)
        => new(true, id, null, null);

    private static WalletResult<Guid> Failure(
        string code,
        string message,
        Guid? topUpId = null)
        => new(false, topUpId ?? Guid.Empty, code, message);

    private async Task<Wallet?> LockWalletAsync(Guid walletId)
    {
        var wallets = await _db.Wallets
            .FromSqlInterpolated(
                $"SELECT * FROM wallets WHERE id = {walletId} FOR UPDATE")
            .ToListAsync();

        return wallets.SingleOrDefault();
    }

    public async Task<WalletResult<Guid>> TopUpAsync(
        Guid customerId,
        Guid walletId,
        Guid? agentId,
        decimal amount,
        string method,
        string idempotencyKey,
        bool simulateDecline = false)
    {
        method = method?.Trim().ToUpperInvariant() ?? "";

        if (customerId == Guid.Empty ||
            walletId == Guid.Empty ||
            amount <= 0 ||
            string.IsNullOrWhiteSpace(idempotencyKey) ||
            idempotencyKey.Length > 100)
        {
            return Failure("INVALID_INPUT", "Invalid top-up information.");
        }

        if (method != "SIMULATED_CARD" && method != "AGENT_CASH")
            return Failure("INVALID_METHOD", "Unsupported top-up method.");

        if (method == "AGENT_CASH" && (agentId == null || agentId == Guid.Empty))
            return Failure("AGENT_REQUIRED", "An agent is required for cash top-ups.");

        if (method == "SIMULATED_CARD" && agentId != null)
            return Failure("INVALID_AGENT", "Card top-ups must not include an agent.");

        if (method == "AGENT_CASH" && simulateDecline)
            return Failure("INVALID_INPUT", "Card decline simulation only applies to card top-ups.");

        await using var transaction = await _db.Database.BeginTransactionAsync();

        // Lock the wallet first to preserve the existing wallet-not-found behavior.
        var wallet = await LockWalletAsync(walletId);

        if (wallet == null)
            return Failure("WALLET_NOT_FOUND", "Wallet does not exist.");

        // Lock the customer row so top-ups are serialized with Support block/unblock operations.
        var customer = await _db.Customers
            .FromSqlInterpolated(
                $"SELECT * FROM customers WHERE user_id = {customerId} FOR UPDATE")
            .SingleOrDefaultAsync();

        if (customer == null)
            return Failure("CUSTOMER_NOT_FOUND", "Customer does not exist.");

        // Reject blocked customers before checking idempotency, including retries of old requests.
        if (!string.IsNullOrWhiteSpace(customer.ManualBlockReason))
        {
            return Failure(
                "CUSTOMER_MANUALLY_BLOCKED",
                "Your account is restricted from making top-ups. Please contact Support.");
        }

        // Check idempotency only after confirming that the customer is not manually blocked.
        var existingTopUp = await _db.WalletTopUps
            .FirstOrDefaultAsync(t => t.IdempotencyKey == idempotencyKey);

        if (existingTopUp != null)
        {
            bool sameRequest =
                existingTopUp.CustomerId == customerId &&
                existingTopUp.WalletId == walletId &&
                existingTopUp.Amount == amount &&
                existingTopUp.Method == method &&
                existingTopUp.AgentId == agentId;

            if (!sameRequest)
                return Failure("IDEMPOTENCY_CONFLICT", "This key was used for another top-up.");

            if (existingTopUp.Status == "SUCCESS")
                return Success(existingTopUp.Id);

            return Failure(
                "CARD_DECLINED",
                "This top-up was previously declined.",
                existingTopUp.Id);
        }

        if (wallet.OwnerUserId != customerId || wallet.WalletType != "CUSTOMER")
            return Failure("WALLET_OWNERSHIP_ERROR", "This wallet does not belong to the customer.");

        if (wallet.Currency != "EGP")
            return Failure("UNSUPPORTED_CURRENCY", "Only EGP top-ups are supported.");

        if (method == "AGENT_CASH")
        {
            bool agentExists = await _db.Agents
                .AnyAsync(a => a.UserId == agentId);

            if (!agentExists)
                return Failure("AGENT_NOT_FOUND", "Agent does not exist.");
        }

        bool declined = method == "SIMULATED_CARD" && simulateDecline;

        var topUp = new WalletTopUp
        {
            CustomerId = customerId,
            WalletId = walletId,
            AgentId = agentId,
            IdempotencyKey = idempotencyKey,
            Method = method,
            Amount = amount,
            Status = declined ? "FAILED" : "SUCCESS",
            ExternalReference = null,
            CreatedAt = DateTime.UtcNow
        };

        _db.WalletTopUps.Add(topUp);

        if (!declined)
        {
            wallet.AvailableBalance += amount;
            wallet.UpdatedAt = DateTime.UtcNow;

            _db.LedgerEntries.Add(new LedgerEntry
            {
                WalletId = walletId,
                TopUpId = topUp.Id,
                EntryType = "TOP_UP",
                BalanceBucket = "AVAILABLE",
                Amount = amount,
                IdempotencyKey = $"topup:{topUp.Id:N}",
                CreatedAt = DateTime.UtcNow
            });
        }

        // Records the top-up outcome through the shared audit service.
        // LogAsync saves the top-up, ledger entry, and audit record in the current transaction.
        await _auditLog.LogAsync(
            method == "AGENT_CASH" ? agentId : customerId,
            method == "AGENT_CASH" ? "AGENT" : "CUSTOMER",
            declined ? "TOP_UP_DECLINED" : "TOP_UP_COMPLETED",
            "TOP_UP",
            topUp.Id,
            declined
                ? "Simulated card decline."
                : "Wallet top-up processed.",
            JsonSerializer.Serialize(new
            {
                customerId,
                walletId,
                agentId,
                amount,
                method,
                status = topUp.Status
            }));

        await transaction.CommitAsync();

        if (declined)
        {
            return Failure(
                "CARD_DECLINED",
                "The simulated card payment was declined.",
                topUp.Id);
        }

        return Success(topUp.Id);
    }
}