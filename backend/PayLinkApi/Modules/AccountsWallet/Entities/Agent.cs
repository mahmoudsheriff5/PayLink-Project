
namespace PayLinkApi.Modules.AccountsWallet.Entities;

// Stores an agent's terminal identifier and commission rate.
public class Agent
{
    public Guid UserId { get; set; }

    public string TerminalId { get; set; } = string.Empty;

    public decimal CommissionRate { get; set; } = 0.4000m;

    public User User { get; set; } = null!;
}
