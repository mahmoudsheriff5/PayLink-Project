using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayLinkApi.Modules.Notifications.DTOs;
using PayLinkApi.Modules.Notifications.Options;

namespace PayLinkApi.Modules.Notifications.Providers;

// Abstraction for an outbound notification channel provider (SMS, PUSH, EMAIL).
public interface INotificationChannelProvider
{
    string Channel { get; }

    Task<NotificationDeliveryResult> SendAsync(
        Guid recipientUserId,
        string recipientAddress,
        string message,
        CancellationToken cancellationToken = default);
}

public sealed class MockSmsNotificationProvider : INotificationChannelProvider
{
    private readonly IOptionsMonitor<NotificationOptions> _options;
    private readonly ILogger<MockSmsNotificationProvider> _logger;

    public MockSmsNotificationProvider(
        IOptionsMonitor<NotificationOptions> options,
        ILogger<MockSmsNotificationProvider> logger)
    {
        _options = options;
        _logger = logger;
    }

    public string Channel => "SMS";

    public Task<NotificationDeliveryResult> SendAsync(
        Guid recipientUserId,
        string recipientAddress,
        string message,
        CancellationToken cancellationToken = default)
    {
        if (_options.CurrentValue.SimulateSmsFailure)
        {
            _logger.LogWarning("Simulated SMS provider outage for user {UserId}.", recipientUserId);
            return Task.FromResult(new NotificationDeliveryResult(false, "SMS provider unavailable (503)."));
        }

        _logger.LogInformation("Mock SMS sent to {Phone} (user {UserId}): {Message}", recipientAddress, recipientUserId, message);
        return Task.FromResult(new NotificationDeliveryResult(true));
    }
}

public sealed class MockPushNotificationProvider : INotificationChannelProvider
{
    private readonly IOptionsMonitor<NotificationOptions> _options;
    private readonly ILogger<MockPushNotificationProvider> _logger;

    public MockPushNotificationProvider(
        IOptionsMonitor<NotificationOptions> options,
        ILogger<MockPushNotificationProvider> logger)
    {
        _options = options;
        _logger = logger;
    }

    public string Channel => "PUSH";

    public Task<NotificationDeliveryResult> SendAsync(
        Guid recipientUserId,
        string recipientAddress,
        string message,
        CancellationToken cancellationToken = default)
    {
        if (_options.CurrentValue.SimulatePushFailure)
        {
            _logger.LogWarning("Simulated Push provider outage for user {UserId}.", recipientUserId);
            return Task.FromResult(new NotificationDeliveryResult(false, "Push provider unavailable (503)."));
        }

        _logger.LogInformation("Mock PUSH sent to user {UserId}: {Message}", recipientUserId, message);
        return Task.FromResult(new NotificationDeliveryResult(true));
    }
}

public sealed class MockEmailNotificationProvider : INotificationChannelProvider
{
    private readonly IOptionsMonitor<NotificationOptions> _options;
    private readonly ILogger<MockEmailNotificationProvider> _logger;

    public MockEmailNotificationProvider(
        IOptionsMonitor<NotificationOptions> options,
        ILogger<MockEmailNotificationProvider> logger)
    {
        _options = options;
        _logger = logger;
    }

    public string Channel => "EMAIL";

    public Task<NotificationDeliveryResult> SendAsync(
        Guid recipientUserId,
        string recipientAddress,
        string message,
        CancellationToken cancellationToken = default)
    {
        if (_options.CurrentValue.SimulateEmailFailure)
        {
            _logger.LogWarning("Simulated Email provider outage for user {UserId}.", recipientUserId);
            return Task.FromResult(new NotificationDeliveryResult(false, "Email provider unavailable (503)."));
        }

        _logger.LogInformation("Mock EMAIL sent to {Email} (user {UserId}): {Message}", recipientAddress, recipientUserId, message);
        return Task.FromResult(new NotificationDeliveryResult(true));
    }
}
