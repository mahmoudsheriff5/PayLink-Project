
namespace PayLinkApi.Modules.AccountsWallet.Entities;

// Records a customer wallet top-up, its funding method, status, and idempotency key.
public class WalletTopUp
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid CustomerId { get; set; }
    public Guid WalletId { get; set; }
    public Guid? AgentId { get; set; }

    public string IdempotencyKey { get; set; } = string.Empty;
    public string Method { get; set; } = string.Empty;

    public decimal Amount { get; set; }

    public string Status { get; set; } = "PENDING";
    public string? ExternalReference { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Customer Customer { get; set; } = null!;
    public Wallet Wallet { get; set; } = null!;
    public Agent? Agent { get; set; }
}
