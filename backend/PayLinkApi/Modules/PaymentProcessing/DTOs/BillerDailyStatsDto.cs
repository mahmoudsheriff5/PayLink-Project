namespace PayLinkApi.Modules.PaymentProcessing.DTOs;

/// <summary>Daily payment and financial totals for one biller.</summary>
public sealed record BillerDailyStatsDto(
    Guid BillerId,
    string BillerName,
    int PaymentCount,
    decimal PaymentsTotal,
    decimal FeesEarned,
    decimal CommissionsPaid,
    int Failures);

/// <summary>Daily PayLink payment totals grouped by biller.</summary>
public sealed record DailyPaymentStatsResponseDto(
    DateOnly Date,
    bool HasActivity,
    IReadOnlyList<BillerDailyStatsDto> Billers);
