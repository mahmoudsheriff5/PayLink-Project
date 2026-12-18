using PayLinkApi.Modules.PaymentProcessing.Entities;

namespace PayLinkApi.Modules.Notifications.Entities;

// Join table linking a refund request to the notifications triggered by its completion.
public class RefundNotification
{
    public Guid RefundRequestId { get; set; }
    public Guid NotificationId { get; set; }

    public RefundRequest RefundRequest { get; set; } = null!;
    public Notification Notification { get; set; } = null!;
}
