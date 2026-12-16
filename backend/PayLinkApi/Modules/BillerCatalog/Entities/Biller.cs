namespace PayLinkApi.Modules.BillerCatalog.Entities;

// Represents an external utility or service provider integrated with PayLink.
public class Biller
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Protocol { get; set; } = string.Empty;
    public string EndpointUrl { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 10;
    public string? AdapterConfigJson { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public ICollection<BillerService> Services { get; set; } = [];
}
