
namespace PayLinkApi.Modules.AccountsWallet.Entities;

// Stores a wallet's owner, type, currency, and transactionally maintained balance projections.
public class Wallet
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid? OwnerUserId { get; set; }

    public string WalletType { get; set; } = "CUSTOMER";
    public string Currency { get; set; } = "EGP";

    public decimal AvailableBalance { get; set; } = 0.00m;
    public decimal HeldBalance { get; set; } = 0.00m;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public User? OwnerUser { get; set; }
}
