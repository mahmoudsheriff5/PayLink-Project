namespace PayLinkApi.Modules.Reconciliation.DTOs;

public sealed record SettlementLineItemDto(
    string BillerReference,
    decimal SettledAmount);

public sealed record CreateSettlementBatchRequestDto(
    Guid? BillerId,
    string? BillerCode,
    DateOnly SettlementDate,
    string FileName,
    string? CsvContent = null,
    IReadOnlyList<SettlementLineItemDto>? Records = null);

public sealed record SettlementRecordDto(
    Guid Id,
    Guid? PaymentId,
    string BillerReference,
    decimal SettledAmount,
    string ReconciliationStatus,
    string? DiscrepancyNotes);

public sealed record ReconciliationReportDto(
    Guid BatchId,
    Guid BillerId,
    string BillerCode,
    DateOnly SettlementDate,
    string FileName,
    string Status,
    string? ErrorDetails,
    DateTime ProcessedAt,
    int TotalRecords,
    int MatchedCount,
    int MismatchCount,
    int MissingInPayLinkCount,
    int MissingInBillerCount,
    IReadOnlyList<SettlementRecordDto> Records);

public sealed record ReconciliationResult<T>(
    bool IsSuccess,
    T? Data,
    string? ErrorCode,
    string? ErrorMessage)
{
    public static ReconciliationResult<T> Ok(T data) => new(true, data, null, null);
    public static ReconciliationResult<T> Fail(string errorCode, string errorMessage) => new(false, default, errorCode, errorMessage);
}
