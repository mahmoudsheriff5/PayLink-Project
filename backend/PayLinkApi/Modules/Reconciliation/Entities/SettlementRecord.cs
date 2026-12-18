using PayLinkApi.Modules.PaymentProcessing.Entities;

namespace PayLinkApi.Modules.Reconciliation.Entities;

// Stores one reconciled line item from a biller settlement batch and any discrepancy found.
public class SettlementRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid BatchId { get; set; }
    public Guid? PaymentId { get; set; }

    public string BillerReference { get; set; } = string.Empty;
    public decimal SettledAmount { get; set; }
    public string ReconciliationStatus { get; set; } = string.Empty; // MATCHED, MISMATCH, MISSING_IN_PAYLINK, MISSING_IN_BILLER
    public string? DiscrepancyNotes { get; set; }

    public SettlementBatch Batch { get; set; } = null!;
    public Payment? Payment { get; set; }
}
