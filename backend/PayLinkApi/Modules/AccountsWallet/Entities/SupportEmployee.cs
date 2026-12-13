
namespace PayLinkApi.Modules.AccountsWallet.Entities;

// Stores the support level assigned to a PayLink customer-support employee.
public class SupportEmployee
{
    public Guid UserId { get; set; }

    public string SupportTier { get; set; } = string.Empty;

    public User User { get; set; } = null!;
}
