namespace PayLinkApi.Modules.Notifications.Options;

// Configuration options for notification retries and mock provider fault injection.
public sealed class NotificationOptions
{
    public int MaxRetries { get; set; } = 3;
    public int RetryDelayMs { get; set; } = 0;
    public bool SimulateSmsFailure { get; set; }
    public bool SimulatePushFailure { get; set; }
    public bool SimulateEmailFailure { get; set; }
}
