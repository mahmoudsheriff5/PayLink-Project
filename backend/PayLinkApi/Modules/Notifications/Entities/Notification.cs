using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.PaymentProcessing.Entities;

namespace PayLinkApi.Modules.Notifications.Entities;

// Stores an outbound customer notification (SMS, EMAIL, or PUSH) and its retry state.
public class Notification
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid? PaymentId { get; set; }
    public Guid RecipientUserId { get; set; }

    public string Channel { get; set; } = string.Empty; // SMS, EMAIL, PUSH
    public string Status { get; set; } = "PENDING"; // PENDING, SENT, UNDELIVERED
    public string Message { get; set; } = string.Empty;

    public int AttemptCount { get; set; }
    public DateTime? NextRetryAt { get; set; }
    public string? LastError { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Payment? Payment { get; set; }
    public User RecipientUser { get; set; } = null!;
    public ICollection<RefundNotification> RefundNotifications { get; set; } = new List<RefundNotification>();
}
