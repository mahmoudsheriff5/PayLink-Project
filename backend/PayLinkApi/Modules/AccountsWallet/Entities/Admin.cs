
namespace PayLinkApi.Modules.AccountsWallet.Entities;

// Stores the department associated with a PayLink administrator account.
public class Admin
{
    public Guid UserId { get; set; }

    public string Department { get; set; } = string.Empty;

    public User User { get; set; } = null!;
}
