using Microsoft.EntityFrameworkCore;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.PaymentProcessing.DTOs;

namespace PayLinkApi.Modules.PaymentProcessing.Services;

public sealed class PaymentQueryService : IPaymentQueryService
{
    private readonly PayLinkDbContext _db;
    private readonly IBillerCatalog _catalog;

    public PaymentQueryService(PayLinkDbContext db, IBillerCatalog catalog)
    {
        _db = db;
        _catalog = catalog;
    }

    public async Task<WalletResult<PaymentDetailsResponseDto>> GetByReferenceAsync(
        string referenceCode,
        Guid requesterId,
        string requesterRole,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(referenceCode) || requesterId == Guid.Empty)
            return Failure<PaymentDetailsResponseDto>("INVALID_INPUT", "A reference code and requester are required.");

        var payment = await _db.Payments
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.ReferenceCode == referenceCode.Trim(),
                cancellationToken);
        if (payment == null)
            return Failure<PaymentDetailsResponseDto>("PAYMENT_NOT_FOUND", "Payment does not exist.");

        bool authorized = requesterRole.ToUpperInvariant() switch
        {
            "CUSTOMER" => payment.CustomerId == requesterId,
            "AGENT" => payment.AgentId == requesterId,
            "SUPPORT" => true,
            _ => false
        };
        if (!authorized)
            return Failure<PaymentDetailsResponseDto>("FORBIDDEN", "You cannot view this payment.");

        var history = await _db.PaymentStatusHistory
            .AsNoTracking()
            .Where(item => item.PaymentId == payment.Id)
            .OrderBy(item => item.ChangedAt)
            .ThenBy(item => item.Id)
            .Select(item => new PaymentHistoryItemDto(
                item.FromStatus,
                item.ToStatus,
                item.Reason,
                item.ChangedByUserId,
                new DateTimeOffset(item.ChangedAt, TimeSpan.Zero)))
            .ToListAsync(cancellationToken);

        return Success(new PaymentDetailsResponseDto(
            PaymentResponse(payment),
            history));
    }

    public async Task<WalletResult<DailyPaymentStatsResponseDto>> GetDailyStatsAsync(
        DateOnly date,
        CancellationToken cancellationToken = default)
    {
        var startUtc = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        var endUtc = startUtc.AddDays(1);

        var payments = await _db.Payments
            .AsNoTracking()
            .Where(payment => payment.CreatedAt >= startUtc && payment.CreatedAt < endUtc)
            .Select(payment => new
            {
                payment.ServiceId,
                payment.TotalAmount,
                payment.Status
            })
            .ToListAsync(cancellationToken);

        var feeAndCommissionEntries = await (
                from entry in _db.LedgerEntries.AsNoTracking()
                join payment in _db.Payments.AsNoTracking()
                    on entry.PaymentId equals payment.Id
                where entry.CreatedAt >= startUtc &&
                      entry.CreatedAt < endUtc &&
                      (entry.EntryType == "FEE_INCOME" || entry.EntryType == "AGENT_COMMISSION")
                select new
                {
                    payment.ServiceId,
                    entry.EntryType,
                    entry.Amount
                })
            .ToListAsync(cancellationToken);

        var failures = await (
                from history in _db.PaymentStatusHistory.AsNoTracking()
                join payment in _db.Payments.AsNoTracking()
                    on history.PaymentId equals payment.Id
                where history.ToStatus == "FAILED" &&
                      history.ChangedAt >= startUtc &&
                      history.ChangedAt < endUtc
                select payment.ServiceId)
            .ToListAsync(cancellationToken);

        var serviceIds = payments.Select(item => item.ServiceId)
            .Concat(feeAndCommissionEntries.Select(item => item.ServiceId))
            .Concat(failures)
            .Distinct()
            .ToArray();

        var billerServices = serviceIds.Length == 0
            ? Array.Empty<BillerServiceInfo>()
            : await _catalog.GetServicesAsync(serviceIds, cancellationToken);

        var serviceToBiller = billerServices.ToDictionary(item => item.ServiceId);
        var missingServiceIds = serviceIds
            .Where(serviceId => !serviceToBiller.ContainsKey(serviceId))
            .ToArray();
        if (missingServiceIds.Length > 0)
        {
            return Failure<DailyPaymentStatsResponseDto>(
                "BILLER_CATALOG_INCOMPLETE",
                "The biller catalog could not resolve every service in the report.");
        }

        var totals = new Dictionary<Guid, DailyStatsAccumulator>();

        DailyStatsAccumulator ForService(Guid serviceId)
        {
            var service = serviceToBiller[serviceId];
            if (!totals.TryGetValue(service.BillerId, out var accumulator))
            {
                accumulator = new DailyStatsAccumulator(service.BillerName);
                totals.Add(service.BillerId, accumulator);
            }

            return accumulator;
        }

        foreach (var payment in payments)
        {
            var accumulator = ForService(payment.ServiceId);
            accumulator.PaymentCount++;
            if (payment.Status == "COMPLETED")
                accumulator.PaymentsTotal += payment.TotalAmount;
        }

        foreach (var entry in feeAndCommissionEntries)
        {
            var accumulator = ForService(entry.ServiceId);
            if (entry.EntryType == "FEE_INCOME")
                accumulator.FeesEarned += entry.Amount;
            else
                accumulator.CommissionsPaid += entry.Amount;
        }

        foreach (var serviceId in failures)
            ForService(serviceId).Failures++;

        var result = totals
            .Select(item => new BillerDailyStatsDto(
                item.Key,
                item.Value.BillerName,
                item.Value.PaymentCount,
                RoundMoney(item.Value.PaymentsTotal),
                RoundMoney(item.Value.FeesEarned),
                RoundMoney(item.Value.CommissionsPaid),
                item.Value.Failures))
            .OrderBy(item => item.BillerName)
            .ToArray();

        return Success(new DailyPaymentStatsResponseDto(date, result.Length > 0, result));
    }

    private static PaymentResponseDto PaymentResponse(Modules.PaymentProcessing.Entities.Payment payment)
        => new(
            payment.Id,
            payment.ReferenceCode,
            payment.Status,
            payment.BillAmount,
            payment.FeeAmount,
            payment.TotalAmount,
            payment.CommissionAmount,
            payment.FailureReason,
            payment.BillerReference,
            new DateTimeOffset(payment.CreatedAt, TimeSpan.Zero),
            new DateTimeOffset(payment.UpdatedAt, TimeSpan.Zero));

    private static decimal RoundMoney(decimal amount)
        => Math.Round(amount, 2, MidpointRounding.AwayFromZero);

    private static WalletResult<T> Success<T>(T data)
        => new(true, data, null, null);

    private static WalletResult<T> Failure<T>(string code, string message)
        => new(false, default, code, message);

    private sealed class DailyStatsAccumulator(string billerName)
    {
        public string BillerName { get; } = billerName;
        public int PaymentCount { get; set; }
        public decimal PaymentsTotal { get; set; }
        public decimal FeesEarned { get; set; }
        public decimal CommissionsPaid { get; set; }
        public int Failures { get; set; }
    }
}
