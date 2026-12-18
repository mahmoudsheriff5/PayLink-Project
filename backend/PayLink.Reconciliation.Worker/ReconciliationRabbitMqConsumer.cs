using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayLink.Shared.DTOs;
using PayLink.Shared.Messaging;
using PayLinkApi.Modules.Reconciliation.DTOs;
using PayLinkApi.Modules.Reconciliation.Services;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace PayLink.Reconciliation.Worker;

// Background worker consuming settlement batch upload events from RabbitMQ and running reconciliation.
public sealed class ReconciliationRabbitMqConsumer : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly RabbitMqOptions _options;
    private readonly ILogger<ReconciliationRabbitMqConsumer> _logger;
    private IConnection? _connection;
    private IModel? _channel;

    public ReconciliationRabbitMqConsumer(
        IServiceScopeFactory scopeFactory,
        IOptions<RabbitMqOptions> options,
        ILogger<ReconciliationRabbitMqConsumer> logger)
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
                _connection = factory.CreateConnection("paylink-reconciliation-worker");
                _channel = _connection.CreateModel();

                _channel.ExchangeDeclare(
                    exchange: PayLinkMessagingTopology.EventsExchange,
                    type: ExchangeType.Topic,
                    durable: true,
                    autoDelete: false);

                _channel.QueueDeclare(
                    queue: PayLinkMessagingTopology.ReconciliationQueue,
                    durable: true,
                    exclusive: false,
                    autoDelete: false);

                _channel.QueueBind(
                    PayLinkMessagingTopology.ReconciliationQueue,
                    PayLinkMessagingTopology.EventsExchange,
                    PayLinkMessagingTopology.SettlementUploadedRoutingKey);

                _channel.BasicQos(prefetchSize: 0, prefetchCount: 5, global: false);

                var consumer = new AsyncEventingBasicConsumer(_channel);
                consumer.Received += HandleMessageAsync;

                _channel.BasicConsume(
                    queue: PayLinkMessagingTopology.ReconciliationQueue,
                    autoAck: false,
                    consumer: consumer);

                _logger.LogInformation(
                    "PayLink.Reconciliation.Worker connected to RabbitMQ ({Host}:{Port}) and listening on '{Queue}'.",
                    _options.HostName,
                    _options.Port,
                    PayLinkMessagingTopology.ReconciliationQueue);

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
                    "Reconciliation worker failed connecting to RabbitMQ at {Host}:{Port}. Retrying in 3s...",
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
            var evt = JsonSerializer.Deserialize<SettlementBatchUploadedEvent>(json);
            if (evt is not null)
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var reconciliationService = scope.ServiceProvider.GetRequiredService<IReconciliationService>();

                var request = new CreateSettlementBatchRequestDto(
                    evt.BillerId,
                    evt.BillerCode,
                    evt.SettlementDate,
                    evt.FileName,
                    evt.CsvContent);

                var result = await reconciliationService.ProcessSettlementBatchAsync(request, evt.ActorUserId);
                if (result.IsSuccess)
                {
                    _logger.LogInformation(
                        "Reconciled batch {BatchId} ({FileName}): matched={Matched}, mismatch={Mismatch}, missingInPayLink={MissingInPayLink}, missingInBiller={MissingInBiller}.",
                        result.Data!.BatchId,
                        evt.FileName,
                        result.Data.MatchedCount,
                        result.Data.MismatchCount,
                        result.Data.MissingInPayLinkCount,
                        result.Data.MissingInBillerCount);
                }
                else
                {
                    _logger.LogWarning(
                        "Reconciliation batch '{FileName}' failed: {ErrorCode} - {ErrorMessage}",
                        evt.FileName,
                        result.ErrorCode,
                        result.ErrorMessage);
                }
            }

            _channel?.BasicAck(ea.DeliveryTag, multiple: false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing settlement batch message from RabbitMQ.");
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
