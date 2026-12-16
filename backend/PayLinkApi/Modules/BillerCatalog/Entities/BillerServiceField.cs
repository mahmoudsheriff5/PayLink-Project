namespace PayLinkApi.Modules.BillerCatalog.Entities;

// Defines a dynamic customer input field required by a biller service.
public class BillerServiceField
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ServiceId { get; set; }
    public string FieldKey { get; set; } = string.Empty;
    public string DisplayLabel { get; set; } = string.Empty;
    public string DataType { get; set; } = "STRING";
    public string? ValidationRegex { get; set; }
    public bool IsRequired { get; set; } = true;
    public int DisplayOrder { get; set; }

    public BillerService Service { get; set; } = null!;
}
