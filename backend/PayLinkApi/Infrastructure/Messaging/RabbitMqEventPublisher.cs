using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLink.Shared.Messaging;
using RabbitMQ.Client;

namespace PayLinkApi.Infrastructure.Messaging;

// Publishes settlement batch upload events for asynchronous reconciliation processing.
public interface ISettlementBatchEventPublisher
{
    Task PublishSettlementUploadedAsync(
        SettlementBatchUploadedEvent batchEvent,
        CancellationToken cancellationToken = default);
}

// Publishes durable payment, refund, and settlement events to RabbitMQ topic exchange.
public sealed class RabbitMqEventPublisher : IPaymentEventPublisher, ISettlementBatchEventPublisher, IDisposable
{
    private readonly RabbitMqOptions _options;
    private readonly ILogger<RabbitMqEventPublisher> _logger;
    private readonly object _syncLock = new();
    private IConnection? _connection;

    public RabbitMqEventPublisher(
        IOptions<RabbitMqOptions> options,
        ILogger<RabbitMqEventPublisher> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public Task PublishPaymentCompletedAsync(
        PaymentCompletedEvent paymentEvent,
        CancellationToken cancellationToken = default)
    {
        Publish(PayLinkMessagingTopology.PaymentCompletedRoutingKey, paymentEvent);
        return Task.CompletedTask;
    }

    public Task PublishPaymentFailedAsync(
        PaymentFailedEvent paymentEvent,
        CancellationToken cancellationToken = default)
    {
        Publish(PayLinkMessagingTopology.PaymentFailedRoutingKey, paymentEvent);
        return Task.CompletedTask;
    }

    public Task PublishRefundCompletedAsync(
        RefundCompletedEvent refundEvent,
        CancellationToken cancellationToken = default)
    {
        Publish(PayLinkMessagingTopology.RefundCompletedRoutingKey, refundEvent);
        return Task.CompletedTask;
    }

    public Task PublishSettlementUploadedAsync(
        SettlementBatchUploadedEvent batchEvent,
        CancellationToken cancellationToken = default)
    {
        Publish(PayLinkMessagingTopology.SettlementUploadedRoutingKey, batchEvent);
        return Task.CompletedTask;
    }

    public bool CanConnect()
    {
        try
        {
            var connection = GetOrCreateConnection();
            return connection.IsOpen;
        }
        catch
        {
            return false;
        }
    }

    private void Publish<T>(string routingKey, T payload)
    {
        try
        {
            var connection = GetOrCreateConnection();
            using var channel = connection.CreateModel();
            channel.ExchangeDeclare(
                exchange: PayLinkMessagingTopology.EventsExchange,
                type: ExchangeType.Topic,
                durable: true,
                autoDelete: false);

            var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
            var props = channel.CreateBasicProperties();
            props.Persistent = true;
            props.ContentType = "application/json";
            props.Type = typeof(T).Name;
            props.Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

            channel.BasicPublish(
                exchange: PayLinkMessagingTopology.EventsExchange,
                routingKey: routingKey,
                basicProperties: props,
                body: body);

            _logger.LogInformation(
                "Published {EventType} to RabbitMQ exchange '{Exchange}' with routing key '{RoutingKey}'.",
                typeof(T).Name,
                PayLinkMessagingTopology.EventsExchange,
                routingKey);
        }
        catch (Exception ex)
        {
            // Never let broker connectivity issues roll back an already-settled financial payment.
            _logger.LogError(
                ex,
                "Failed to publish {EventType} to RabbitMQ ({RoutingKey}).",
                typeof(T).Name,
                routingKey);
        }
    }

    private IConnection GetOrCreateConnection()
    {
        if (_connection is { IsOpen: true })
        {
            return _connection;
        }

        lock (_syncLock)
        {
            if (_connection is { IsOpen: true })
            {
                return _connection;
            }

            _connection?.Dispose();
            var factory = new ConnectionFactory
            {
                HostName = _options.HostName,
                Port = _options.Port,
                UserName = _options.UserName,
                Password = _options.Password,
                VirtualHost = _options.VirtualHost,
                AutomaticRecoveryEnabled = true
            };

            _connection = factory.CreateConnection("paylink-api-publisher");
            return _connection;
        }
    }

    public void Dispose()
    {
        _connection?.Dispose();
    }
}

// No-op in-process fallback when RabbitMQ is disabled (monolith / local unit test mode).
public sealed class InProcessSettlementBatchEventPublisher : ISettlementBatchEventPublisher
{
    public Task PublishSettlementUploadedAsync(
        SettlementBatchUploadedEvent batchEvent,
        CancellationToken cancellationToken = default) => Task.CompletedTask;
}
