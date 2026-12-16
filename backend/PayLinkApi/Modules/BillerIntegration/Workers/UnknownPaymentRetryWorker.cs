using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.BillerIntegration.Commands;
using PayLinkApi.Modules.BillerIntegration.Options;

namespace PayLinkApi.Modules.BillerIntegration.Workers;

// Background worker that polls due UNKNOWN payments and runs QueryPaymentStatusCommand.
public sealed class UnknownPaymentRetryWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly BillerIntegrationOptions _options;
    private readonly ILogger<UnknownPaymentRetryWorker> _logger;

    public UnknownPaymentRetryWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<BillerIntegrationOptions> options,
        ILogger<UnknownPaymentRetryWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int pollSeconds = _options.RetryPollIntervalSeconds > 0
            ? _options.RetryPollIntervalSeconds
            : 15;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessDuePaymentsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled error while polling UNKNOWN payments.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(pollSeconds), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    public async Task<int> ProcessDuePaymentsAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLinkDbContext>();
        var command = scope.ServiceProvider.GetRequiredService<IUnknownPaymentStatusCommand>();

        var now = DateTime.UtcNow;
        var dueIds = await db.Payments
            .AsNoTracking()
            .Where(payment =>
                payment.Status == "UNKNOWN" &&
                payment.RetryCount < QueryPaymentStatusCommand.MaxRetryAttempts &&
                payment.NextRetryAt != null &&
                payment.NextRetryAt <= now)
            .OrderBy(payment => payment.NextRetryAt)
            .Select(payment => payment.Id)
            .Take(50)
            .ToListAsync(cancellationToken);

        int processed = 0;
        foreach (var paymentId in dueIds)
        {
            try
            {
                await command.ExecuteAsync(paymentId, cancellationToken);
                processed++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Error executing retry command for payment {PaymentId}.", paymentId);
            }
        }

        return processed;
    }
}
