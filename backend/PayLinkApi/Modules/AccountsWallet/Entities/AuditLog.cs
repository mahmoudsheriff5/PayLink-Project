
namespace PayLinkApi.Modules.AccountsWallet.Entities;

// Records who performed an important PayLink action, what changed, and why.
public class AuditLog
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid? ActorUserId { get; set; }

    public string ActorType { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;

    public string EntityType { get; set; } = string.Empty;
    public Guid EntityId { get; set; }

    public string? Reason { get; set; }
    public string? MetadataJson { get; set; }

    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;

    public User? ActorUser { get; set; }
}
