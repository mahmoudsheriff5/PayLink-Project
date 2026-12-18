namespace PayLink.Shared.Messaging;

// Shared RabbitMQ topology constants and configuration options for PayLink's event-driven architecture.
public static class PayLinkMessagingTopology
{
    public const string EventsExchange = "paylink.events";

    public const string PaymentCompletedRoutingKey = "payment.completed";
    public const string PaymentFailedRoutingKey = "payment.failed";
    public const string RefundCompletedRoutingKey = "refund.completed";
    public const string SettlementUploadedRoutingKey = "settlement.uploaded";

    public const string NotificationsQueue = "notifications.payment-events";
    public const string ReconciliationQueue = "reconciliation.settlement-batches";
}

public sealed class RabbitMqOptions
{
    public bool UseRabbitMq { get; set; }
    public string HostName { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string UserName { get; set; } = "guest";
    public string Password { get; set; } = "guest";
    public string VirtualHost { get; set; } = "/";
}
