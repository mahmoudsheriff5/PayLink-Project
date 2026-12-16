namespace PayLinkApi.Modules.BillerCatalog.Entities;

// Represents a payable biller service offered to PayLink customers and agents.
public class BillerService
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BillerId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal MinAmount { get; set; }
    public decimal MaxAmount { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }

    public Biller Biller { get; set; } = null!;
    public ICollection<BillerServiceField> Fields { get; set; } = [];
}
