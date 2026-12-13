
namespace PayLinkApi.Modules.AccountsWallet.Entities;

// Stores customer verification status and temporary or manual payment restrictions.
public class Customer
{
    public Guid UserId { get; set; }

    public string VerificationLevel { get; set; } = "BASIC";

    public DateTime? VelocityBlockedUntil { get; set; }
    public string? ManualBlockReason { get; set; }

    public User User { get; set; } = null!;
}
