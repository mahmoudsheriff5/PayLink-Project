
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;

namespace PayLinkApi.Modules.AccountsWallet.Services;

// Handles wallet balance movements, locking, ledger entries, and audit records.
public class WalletService : IWalletService
{
    private readonly PayLinkDbContext _db;
    private readonly IAuditLogService _auditLog;

    public WalletService(
        PayLinkDbContext db,
        IAuditLogService? auditLog = null)
    {
        _db = db;
        _auditLog = auditLog ?? new AuditLogService(db);
    }

    private static WalletResult<T> Success<T>(T data)
        => new(true, data, null, null);

    private static WalletResult<T> Failure<T>(string code, string message)
        => new(false, default, code, message);

    // Locks a wallet row until the current database transaction finishes.
    private async Task<Wallet?> LockWalletAsync(Guid walletId)
    {
        var wallets = await _db.Wallets
            .FromSqlInterpolated(
                $"SELECT * FROM wallets WHERE id = {walletId} FOR UPDATE")
            .ToListAsync();

        return wallets.SingleOrDefault();
    }

    // Locks the platform wallet before adding platform income.
    private async Task<Wallet?> LockPlatformWalletAsync()
    {
        var wallets = await _db.Wallets
            .FromSqlRaw(
                "SELECT * FROM wallets WHERE wallet_type = 'PLATFORM' ORDER BY id LIMIT 1 FOR UPDATE")
            .ToListAsync();

        return wallets.SingleOrDefault();
    }

    // Records wallet audit events through the shared audit service.
    private Task AddAuditAsync(
        string action,
        string entityType,
        Guid entityId,
        object metadata)
    {
        return _auditLog.LogAsync(
            null,
            "SYSTEM",
            action,
            entityType,
            entityId,
            "Wallet ledger operation.",
            JsonSerializer.Serialize(metadata));
    }

    // Withdraws funds atomically. The wallet row lock serializes withdrawals for a wallet,
    // while the unique ledger idempotency key protects retries across requests/instances.
    public async Task<WalletResult<Guid>> WithdrawFundsAsync(
        Guid walletId,
        decimal amount,
        string idempotencyKey)
    {
        if (walletId == Guid.Empty || amount <= 0m ||
            amount != decimal.Round(amount, 2) ||
            amount > 999999999999.99m ||
            string.IsNullOrWhiteSpace(idempotencyKey) ||
            idempotencyKey.Length > 100)
        {
            return Failure<Guid>("INVALID_INPUT", "Invalid withdrawal information.");
        }

        await using var transaction = await _db.Database.BeginTransactionAsync();

        var wallet = await LockWalletAsync(walletId);
        if (wallet == null)
            return Failure<Guid>("WALLET_NOT_FOUND", "Wallet does not exist.");

        var previousEntry = await _db.LedgerEntries
            .AsNoTracking()
            .SingleOrDefaultAsync(e => e.IdempotencyKey == idempotencyKey);

        if (previousEntry != null)
        {
            if (previousEntry.EntryType == "WITHDRAWAL" &&
                previousEntry.BalanceBucket == "AVAILABLE" &&
                previousEntry.WalletId == walletId &&
                previousEntry.Amount == -amount)
            {
                return Success(previousEntry.Id);
            }

            return Failure<Guid>(
                "IDEMPOTENCY_CONFLICT",
                "This idempotency key was already used for another operation.");
        }

        if (wallet.AvailableBalance < amount)
            return Failure<Guid>("INSUFFICIENT_FUNDS", "Not enough available balance.");

        var now = DateTime.UtcNow;
        var ledgerEntryId = Guid.NewGuid();

        wallet.AvailableBalance -= amount;
        wallet.UpdatedAt = now;

        _db.LedgerEntries.Add(new LedgerEntry
        {
            Id = ledgerEntryId,
            WalletId = walletId,
            EntryType = "WITHDRAWAL",
            BalanceBucket = "AVAILABLE",
            Amount = -amount,
            IdempotencyKey = idempotencyKey,
            CreatedAt = now
        });

        await AddAuditAsync("FUNDS_WITHDRAWN", "WALLET", walletId,
            new { walletId, amount, ledgerEntryId, idempotencyKey });

        await transaction.CommitAsync();
        return Success(ledgerEntryId);
    }

    public async Task<WalletResult<Guid>> HoldFundsAsync(
        Guid walletId,
        decimal amount,
        Guid paymentId,
        string idempotencyKey)
    {
        if (amount <= 0 || paymentId == Guid.Empty ||
            string.IsNullOrWhiteSpace(idempotencyKey) ||
            idempotencyKey.Length > 98)
        {
            return Failure<Guid>("INVALID_INPUT", "Invalid hold information.");
        }

        await using var transaction = await _db.Database.BeginTransactionAsync();

        var wallet = await LockWalletAsync(walletId);

        if (wallet == null)
            return Failure<Guid>("WALLET_NOT_FOUND", "Wallet does not exist.");

        string availableKey = idempotencyKey + ":A";
        string heldKey = idempotencyKey + ":H";

        var previousEntries = await _db.LedgerEntries
            .Where(e => e.IdempotencyKey == availableKey ||
                        e.IdempotencyKey == heldKey)
            .ToListAsync();

        if (previousEntries.Count > 0)
        {
            var availableEntry = previousEntries
                .SingleOrDefault(e => e.IdempotencyKey == availableKey);

            var heldEntry = previousEntries
                .SingleOrDefault(e => e.IdempotencyKey == heldKey);

            bool sameOperation =
                availableEntry != null &&
                heldEntry != null &&
                availableEntry.WalletId == walletId &&
                heldEntry.WalletId == walletId &&
                availableEntry.PaymentId == paymentId &&
                heldEntry.PaymentId == paymentId &&
                availableEntry.Amount == -amount &&
                heldEntry.Amount == amount;

            if (sameOperation)
                return Success(paymentId);

            return Failure<Guid>(
                "IDEMPOTENCY_CONFLICT",
                "This idempotency key was already used for another operation.");
        }

        var existingHold = await _db.LedgerEntries
            .FirstOrDefaultAsync(e =>
                e.PaymentId == paymentId &&
                e.EntryType == "HOLD" &&
                e.BalanceBucket == "HELD");

        if (existingHold != null)
        {
            if (existingHold.WalletId == walletId &&
                existingHold.Amount == amount)
            {
                return Success(paymentId);
            }

            return Failure<Guid>(
                "PAYMENT_ALREADY_HELD",
                "This payment already has a different hold.");
        }

        if (wallet.AvailableBalance < amount)
            return Failure<Guid>("INSUFFICIENT_FUNDS", "Not enough available balance.");

        wallet.AvailableBalance -= amount;
        wallet.HeldBalance += amount;
        wallet.UpdatedAt = DateTime.UtcNow;

        _db.LedgerEntries.AddRange(
            new LedgerEntry
            {
                WalletId = walletId,
                PaymentId = paymentId,
                EntryType = "HOLD",
                BalanceBucket = "AVAILABLE",
                Amount = -amount,
                IdempotencyKey = availableKey,
                CreatedAt = DateTime.UtcNow
            },
            new LedgerEntry
            {
                WalletId = walletId,
                PaymentId = paymentId,
                EntryType = "HOLD",
                BalanceBucket = "HELD",
                Amount = amount,
                IdempotencyKey = heldKey,
                CreatedAt = DateTime.UtcNow
            });

        await AddAuditAsync("FUNDS_HELD", "PAYMENT", paymentId,
            new { walletId, amount, paymentId });

        await transaction.CommitAsync();

        return Success(paymentId);
    }

    public async Task<WalletResult<bool>> ReleaseHoldAsync(Guid paymentId)
    {
        if (paymentId == Guid.Empty)
            return Failure<bool>("INVALID_PAYMENT", "Invalid payment ID.");

        await using var transaction = await _db.Database.BeginTransactionAsync();

        var hold = await _db.LedgerEntries
            .FirstOrDefaultAsync(e =>
                e.PaymentId == paymentId &&
                e.EntryType == "HOLD" &&
                e.BalanceBucket == "HELD");

        if (hold == null)
            return Failure<bool>("HOLD_NOT_FOUND", "No hold exists for this payment.");

        var wallet = await LockWalletAsync(hold.WalletId);

        if (wallet == null)
            return Failure<bool>("WALLET_NOT_FOUND", "Wallet does not exist.");

        bool captured = await _db.LedgerEntries.AnyAsync(e =>
            e.PaymentId == paymentId && e.EntryType == "CAPTURE");

        if (captured)
            return Failure<bool>("ALREADY_CAPTURED", "A captured payment cannot be released.");

        var previousRelease = await _db.LedgerEntries
            .Where(e => e.PaymentId == paymentId && e.EntryType == "RELEASE_HOLD")
            .ToListAsync();

        if (previousRelease.Count == 2)
            return Success(true);

        if (previousRelease.Count > 0)
            return Failure<bool>("LEDGER_INCONSISTENCY", "Incomplete release ledger entries exist.");

        decimal amount = hold.Amount;

        if (wallet.HeldBalance < amount)
            return Failure<bool>("INVALID_HELD_BALANCE", "Held balance is insufficient.");

        wallet.AvailableBalance += amount;
        wallet.HeldBalance -= amount;
        wallet.UpdatedAt = DateTime.UtcNow;

        _db.LedgerEntries.AddRange(
            new LedgerEntry
            {
                WalletId = wallet.Id,
                PaymentId = paymentId,
                EntryType = "RELEASE_HOLD",
                BalanceBucket = "AVAILABLE",
                Amount = amount,
                IdempotencyKey = $"release:{paymentId:N}:A",
                CreatedAt = DateTime.UtcNow
            },
            new LedgerEntry
            {
                WalletId = wallet.Id,
                PaymentId = paymentId,
                EntryType = "RELEASE_HOLD",
                BalanceBucket = "HELD",
                Amount = -amount,
                IdempotencyKey = $"release:{paymentId:N}:H",
                CreatedAt = DateTime.UtcNow
            });

        await AddAuditAsync("FUNDS_RELEASED", "PAYMENT", paymentId,
            new { walletId = wallet.Id, amount, paymentId });

        await transaction.CommitAsync();

        return Success(true);
    }

    public async Task<WalletResult<bool>> SettleHoldAsync(Guid paymentId)
    {
        if (paymentId == Guid.Empty)
            return Failure<bool>("INVALID_PAYMENT", "Invalid payment ID.");

        await using var transaction = await _db.Database.BeginTransactionAsync();

        var hold = await _db.LedgerEntries
            .FirstOrDefaultAsync(e =>
                e.PaymentId == paymentId &&
                e.EntryType == "HOLD" &&
                e.BalanceBucket == "HELD");

        if (hold == null)
            return Failure<bool>("HOLD_NOT_FOUND", "No hold exists for this payment.");

        var wallet = await LockWalletAsync(hold.WalletId);

        if (wallet == null)
            return Failure<bool>("WALLET_NOT_FOUND", "Wallet does not exist.");

        bool alreadyCaptured = await _db.LedgerEntries.AnyAsync(e =>
            e.PaymentId == paymentId && e.EntryType == "CAPTURE");

        if (alreadyCaptured)
            return Success(true);

        bool alreadyReleased = await _db.LedgerEntries.AnyAsync(e =>
            e.PaymentId == paymentId && e.EntryType == "RELEASE_HOLD");

        if (alreadyReleased)
            return Failure<bool>("ALREADY_RELEASED", "A released hold cannot be settled.");

        decimal amount = hold.Amount;

        if (wallet.HeldBalance < amount)
            return Failure<bool>("INVALID_HELD_BALANCE", "Held balance is insufficient.");

        wallet.HeldBalance -= amount;
        wallet.UpdatedAt = DateTime.UtcNow;

        _db.LedgerEntries.Add(new LedgerEntry
        {
            WalletId = wallet.Id,
            PaymentId = paymentId,
            EntryType = "CAPTURE",
            BalanceBucket = "HELD",
            Amount = -amount,
            IdempotencyKey = $"capture:{paymentId:N}",
            CreatedAt = DateTime.UtcNow
        });

        await AddAuditAsync("FUNDS_CAPTURED", "PAYMENT", paymentId,
            new { walletId = wallet.Id, amount, paymentId });

        await transaction.CommitAsync();

        return Success(true);
    }

    public async Task<WalletResult<bool>> CreditFeeIncomeAsync(
        Guid paymentId,
        decimal feeAmount)
    {
        if (paymentId == Guid.Empty || feeAmount <= 0)
            return Failure<bool>("INVALID_INPUT", "Invalid fee information.");

        await using var transaction = await _db.Database.BeginTransactionAsync();

        var platformWallet = await LockPlatformWalletAsync();

        if (platformWallet == null)
            return Failure<bool>("PLATFORM_WALLET_NOT_FOUND", "Platform wallet does not exist.");

        string key = $"fee:{paymentId:N}";

        var previousEntry = await _db.LedgerEntries
            .FirstOrDefaultAsync(e => e.IdempotencyKey == key);

        if (previousEntry != null)
        {
            if (previousEntry.WalletId == platformWallet.Id &&
                previousEntry.Amount == feeAmount)
                return Success(true);

            return Failure<bool>("IDEMPOTENCY_CONFLICT", "Fee was already credited differently.");
        }

        platformWallet.AvailableBalance += feeAmount;
        platformWallet.UpdatedAt = DateTime.UtcNow;

        _db.LedgerEntries.Add(new LedgerEntry
        {
            WalletId = platformWallet.Id,
            PaymentId = paymentId,
            EntryType = "FEE_INCOME",
            BalanceBucket = "AVAILABLE",
            Amount = feeAmount,
            IdempotencyKey = key,
            CreatedAt = DateTime.UtcNow
        });

        await AddAuditAsync("FEE_CREDITED", "PAYMENT", paymentId,
            new { walletId = platformWallet.Id, feeAmount, paymentId });

        await transaction.CommitAsync();

        return Success(true);
    }

    public async Task<WalletResult<bool>> CreditAgentCommissionAsync(
        Guid agentWalletId,
        Guid paymentId,
        decimal commissionAmount)
    {
        if (agentWalletId == Guid.Empty ||
            paymentId == Guid.Empty ||
            commissionAmount <= 0)
        {
            return Failure<bool>("INVALID_INPUT", "Invalid commission information.");
        }

        await using var transaction = await _db.Database.BeginTransactionAsync();

        var wallet = await LockWalletAsync(agentWalletId);

        if (wallet == null)
            return Failure<bool>("WALLET_NOT_FOUND", "Wallet does not exist.");

        if (wallet.WalletType != "AGENT" && wallet.WalletType != "AGENT_COMMISSION")
            return Failure<bool>("NOT_AGENT_WALLET", "The selected wallet does not belong to an agent.");

        string key = $"commission:{paymentId:N}:{agentWalletId:N}";

        var previousEntry = await _db.LedgerEntries
            .FirstOrDefaultAsync(e => e.IdempotencyKey == key);

        if (previousEntry != null)
        {
            if (previousEntry.Amount == commissionAmount &&
                previousEntry.WalletId == agentWalletId)
                return Success(true);

            return Failure<bool>("IDEMPOTENCY_CONFLICT", "Commission was already credited differently.");
        }

        wallet.AvailableBalance += commissionAmount;
        wallet.UpdatedAt = DateTime.UtcNow;

        _db.LedgerEntries.Add(new LedgerEntry
        {
            WalletId = agentWalletId,
            PaymentId = paymentId,
            EntryType = "AGENT_COMMISSION",
            BalanceBucket = "AVAILABLE",
            Amount = commissionAmount,
            IdempotencyKey = key,
            CreatedAt = DateTime.UtcNow
        });

        await AddAuditAsync("AGENT_COMMISSION_CREDITED", "PAYMENT", paymentId,
            new { agentWalletId, commissionAmount, paymentId });

        await transaction.CommitAsync();

        return Success(true);
    }

    public async Task<WalletResult<bool>> CreditCompletedPaymentRefundAsync(
        Guid walletId,
        Guid paymentId,
        Guid refundRequestId,
        decimal refundAmount)
    {
        if (walletId == Guid.Empty ||
            paymentId == Guid.Empty ||
            refundRequestId == Guid.Empty ||
            refundAmount <= 0m ||
            refundAmount != Math.Round(refundAmount, 2, MidpointRounding.AwayFromZero))
        {
            return Failure<bool>("INVALID_INPUT", "Invalid refund information.");
        }

        await using var transaction = await _db.Database.BeginTransactionAsync();

        var wallet = await LockWalletAsync(walletId);
        if (wallet == null)
            return Failure<bool>("WALLET_NOT_FOUND", "Wallet does not exist.");

        var payment = await _db.Payments
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == paymentId);
        if (payment == null)
            return Failure<bool>("PAYMENT_NOT_FOUND", "Payment does not exist.");

        if (payment.Status != "COMPLETED" || payment.WalletId != walletId)
            return Failure<bool>("PAYMENT_NOT_REFUNDABLE", "Only the original wallet of a completed payment can be refunded.");

        string idempotencyKey = $"refund:{refundRequestId:N}";
        var existingEntry = await _db.LedgerEntries
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.IdempotencyKey == idempotencyKey);

        if (existingEntry != null)
        {
            if (existingEntry.EntryType == "REFUND" &&
                existingEntry.PaymentId == paymentId &&
                existingEntry.WalletId == walletId &&
                existingEntry.Amount == refundAmount)
            {
                return Success(true);
            }

            return Failure<bool>("IDEMPOTENCY_CONFLICT", "Refund request was already credited differently.");
        }

        decimal previousRefunds = await _db.LedgerEntries
            .AsNoTracking()
            .Where(item => item.PaymentId == paymentId && item.EntryType == "REFUND")
            .SumAsync(item => (decimal?)item.Amount) ?? 0m;

        if (previousRefunds + refundAmount > payment.TotalAmount)
            return Failure<bool>("REFUND_LIMIT_EXCEEDED", "Total refunds cannot exceed the completed payment amount.");

        var now = DateTime.UtcNow;
        wallet.AvailableBalance += refundAmount;
        wallet.UpdatedAt = now;
        _db.LedgerEntries.Add(new LedgerEntry
        {
            WalletId = walletId,
            PaymentId = paymentId,
            EntryType = "REFUND",
            BalanceBucket = "AVAILABLE",
            Amount = refundAmount,
            IdempotencyKey = idempotencyKey,
            CreatedAt = now
        });

        await AddAuditAsync(
            "COMPLETED_PAYMENT_REFUNDED",
            "PAYMENT",
            paymentId,
            new { walletId, paymentId, refundRequestId, refundAmount });

        await transaction.CommitAsync();
        return Success(true);
    }

    public async Task<WalletResult<WalletBalanceDto>> GetBalanceAsync(Guid walletId)
    {
        var wallet = await _db.Wallets
            .AsNoTracking()
            .FirstOrDefaultAsync(w => w.Id == walletId);

        if (wallet == null)
            return Failure<WalletBalanceDto>("WALLET_NOT_FOUND", "Wallet does not exist.");

        return Success(new WalletBalanceDto(
            wallet.Id,
            wallet.AvailableBalance,
            wallet.HeldBalance));
    }
}
