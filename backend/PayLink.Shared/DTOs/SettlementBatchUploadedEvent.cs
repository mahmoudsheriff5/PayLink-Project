namespace PayLink.Shared.DTOs;

// Event published when a biller settlement file is uploaded for asynchronous reconciliation.
public sealed record SettlementBatchUploadedEvent(
    Guid? BillerId,
    string? BillerCode,
    DateOnly SettlementDate,
    string FileName,
    string? CsvContent,
    Guid? ActorUserId,
    DateTimeOffset UploadedAt);
