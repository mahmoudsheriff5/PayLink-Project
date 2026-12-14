
using PayLink.Shared.Interfaces;
using PayLinkApi.Modules.AccountsWallet.Entities;

namespace PayLinkApi.Infrastructure;

// Records audit events using the application's shared database context.
public sealed class AuditLogService : IAuditLogService
{
    private readonly PayLinkDbContext _db;

    public AuditLogService(PayLinkDbContext db)
    {
        _db = db;
    }

    public async Task LogAsync(
        Guid? actorUserId,
        string actorType,
        string action,
        string entityType,
        Guid entityId,
        string reason,
        string? metadata)
    {
        if (string.IsNullOrWhiteSpace(actorType) ||
            string.IsNullOrWhiteSpace(action) ||
            string.IsNullOrWhiteSpace(entityType) ||
            entityId == Guid.Empty)
        {
            throw new ArgumentException(
                "Required audit log information is missing.");
        }

        _db.AuditLogs.Add(new AuditLog
        {
            ActorUserId = actorUserId,
            ActorType = actorType.Trim(),
            Action = action.Trim(),
            EntityType = entityType.Trim(),
            EntityId = entityId,
            Reason = string.IsNullOrWhiteSpace(reason)
                ? null
                : reason.Trim(),
            MetadataJson = metadata,
            OccurredAt = DateTime.UtcNow
        });

        // SaveChanges participates in an existing transaction when one is active.
        await _db.SaveChangesAsync();
    }
}
