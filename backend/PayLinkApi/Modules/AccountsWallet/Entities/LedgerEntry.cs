
using PayLinkApi.Modules.PaymentProcessing.Entities;

namespace PayLinkApi.Modules.AccountsWallet.Entities;

// Records an immutable financial movement affecting a wallet's available or held balance.
public class LedgerEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid WalletId { get; set; }
    public Guid? PaymentId { get; set; }
    public Guid? TopUpId { get; set; }

    public string EntryType { get; set; } = string.Empty;
    public string BalanceBucket { get; set; } = string.Empty;

    public decimal Amount { get; set; }

    public string IdempotencyKey { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Wallet Wallet { get; set; } = null!;
    public Payment? Payment { get; set; }
    public WalletTopUp? TopUp { get; set; }
}
