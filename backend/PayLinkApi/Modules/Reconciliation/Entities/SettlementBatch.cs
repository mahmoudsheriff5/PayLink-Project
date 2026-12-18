using PayLinkApi.Modules.BillerCatalog.Entities;

namespace PayLinkApi.Modules.Reconciliation.Entities;

// Represents a biller's daily settlement file batch ingested for reconciliation.
public class SettlementBatch
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid BillerId { get; set; }
    public DateOnly SettlementDate { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string Status { get; set; } = "PROCESSING"; // PROCESSING, COMPLETED, FAILED
    public string? ErrorDetails { get; set; }
    public DateTime ProcessedAt { get; set; } = DateTime.UtcNow;

    public Biller Biller { get; set; } = null!;
    public ICollection<SettlementRecord> Records { get; set; } = new List<SettlementRecord>();
}
