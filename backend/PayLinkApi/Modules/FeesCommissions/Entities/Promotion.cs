namespace PayLinkApi.Modules.FeesCommissions.Entities;

// Stores a time-bounded fee-waiver promotion for a biller.
public class Promotion
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid BillerId { get; set; }
    public string Name { get; set; } = string.Empty;

    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }
    public bool IsActive { get; set; } = true;
}
