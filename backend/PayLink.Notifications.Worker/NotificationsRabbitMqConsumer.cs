using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayLink.Shared.DTOs;
using PayLink.Shared.Messaging;
using PayLinkApi.Modules.Notifications.Services;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace PayLink.Notifications.Worker;

// Background worker consuming payment/refund lifecycle events from RabbitMQ and dispatching notifications.
public sealed class NotificationsRabbitMqConsumer : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly RabbitMqOptions _options;
    private readonly ILogger<NotificationsRabbitMqConsumer> _logger;
    private IConnection? _connection;
    private IModel? _channel;

    public NotificationsRabbitMqConsumer(
        IServiceScopeFactory scopeFactory,
        IOptions<RabbitMqOptions> options,
        ILogger<NotificationsRabbitMqConsumer> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var factory = new ConnectionFactory
        {
            HostName = _options.HostName,
            Port = _options.Port,
            UserName = _options.UserName,
            Password = _options.Password,
            VirtualHost = _options.VirtualHost,
            DispatchConsumersAsync = true,
            AutomaticRecoveryEnabled = true
        };

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                _connection = factory.CreateConnection("paylink-notifications-worker");
                _channel = _connection.CreateModel();

                _channel.ExchangeDeclare(
                    exchange: PayLinkMessagingTopology.EventsExchange,
                    type: ExchangeType.Topic,
                    durable: true,
                    autoDelete: false);

                _channel.QueueDeclare(
                    queue: PayLinkMessagingTopology.NotificationsQueue,
                    durable: true,
                    exclusive: false,
                    autoDelete: false);

                _channel.QueueBind(
                    PayLinkMessagingTopology.NotificationsQueue,
                    PayLinkMessagingTopology.EventsExchange,
                    PayLinkMessagingTopology.PaymentCompletedRoutingKey);
                _channel.QueueBind(
                    PayLinkMessagingTopology.NotificationsQueue,
                    PayLinkMessagingTopology.EventsExchange,
                    PayLinkMessagingTopology.PaymentFailedRoutingKey);
                _channel.QueueBind(
                    PayLinkMessagingTopology.NotificationsQueue,
                    PayLinkMessagingTopology.EventsExchange,
                    PayLinkMessagingTopology.RefundCompletedRoutingKey);

                _channel.BasicQos(prefetchSize: 0, prefetchCount: 10, global: false);

                var consumer = new AsyncEventingBasicConsumer(_channel);
                consumer.Received += HandleMessageAsync;

                _channel.BasicConsume(
                    queue: PayLinkMessagingTopology.NotificationsQueue,
                    autoAck: false,
                    consumer: consumer);

                _logger.LogInformation(
                    "PayLink.Notifications.Worker connected to RabbitMQ ({Host}:{Port}) and listening on '{Queue}'.",
                    _options.HostName,
                    _options.Port,
                    PayLinkMessagingTopology.NotificationsQueue);

                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Notifications worker failed connecting to RabbitMQ at {Host}:{Port}. Retrying in 3s...",
                    _options.HostName,
                    _options.Port);
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }

    private async Task HandleMessageAsync(object sender, BasicDeliverEventArgs ea)
    {
        var json = Encoding.UTF8.GetString(ea.Body.ToArray());

        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var notificationService = scope.ServiceProvider.GetRequiredService<INotificationService>();

            switch (ea.RoutingKey)
            {
                case PayLinkMessagingTopology.PaymentCompletedRoutingKey:
                    var completed = JsonSerializer.Deserialize<PaymentCompletedEvent>(json);
                    if (completed is not null)
                    {
                        await notificationService.SendPaymentCompletedAsync(completed);
                    }
                    break;

                case PayLinkMessagingTopology.PaymentFailedRoutingKey:
                    var failed = JsonSerializer.Deserialize<PaymentFailedEvent>(json);
                    if (failed is not null)
                    {
                        await notificationService.SendPaymentFailedAsync(failed);
                    }
                    break;

                case PayLinkMessagingTopology.RefundCompletedRoutingKey:
                    var refunded = JsonSerializer.Deserialize<RefundCompletedEvent>(json);
                    if (refunded is not null)
                    {
                        await notificationService.SendRefundCompletedAsync(refunded);
                    }
                    break;

                default:
                    _logger.LogWarning("Ignoring unknown routing key '{RoutingKey}'.", ea.RoutingKey);
                    break;
            }

            _channel?.BasicAck(ea.DeliveryTag, multiple: false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing RabbitMQ message on routing key '{RoutingKey}'.", ea.RoutingKey);
            _channel?.BasicNack(ea.DeliveryTag, multiple: false, requeue: false);
        }
    }

    public override void Dispose()
    {
        _channel?.Dispose();
        _connection?.Dispose();
        base.Dispose();
    }
}
