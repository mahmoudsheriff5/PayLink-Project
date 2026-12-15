using PayLinkApi.Modules.AccountsWallet.Entities;

namespace PayLinkApi.Modules.PaymentProcessing.Entities;

// Records each state transition in a payment's lifecycle.
public class PaymentStatusHistory
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid PaymentId { get; set; }

    public string? FromStatus { get; set; }
    public string ToStatus { get; set; } = string.Empty;
    public string? Reason { get; set; }

    public Guid? ChangedByUserId { get; set; }
    public DateTime ChangedAt { get; set; } = DateTime.UtcNow;

    public Payment Payment { get; set; } = null!;
    public User? ChangedByUser { get; set; }
}
