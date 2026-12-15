using PayLinkApi.Modules.AccountsWallet.Entities;

namespace PayLinkApi.Modules.PaymentProcessing.Entities;

// Stores a customer's refund request for a completed payment and its support review status.
public class RefundRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid PaymentId { get; set; }
    public Guid RequestedByUserId { get; set; }
    public Guid? ReviewedByUserId { get; set; }

    public string Reason { get; set; } = string.Empty;
    public string Status { get; set; } = "PENDING_APPROVAL";

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ReviewedAt { get; set; }

    public Payment Payment { get; set; } = null!;
    public User RequestedByUser { get; set; } = null!;
    public SupportEmployee? ReviewedBySupportEmployee { get; set; }
}
