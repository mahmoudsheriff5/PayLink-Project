
namespace PayLink.Shared.Interfaces;

// Defines the contract for recording user actions and financial events in PayLink's audit log.
public interface IAuditLogService
{
    Task LogAsync(
        Guid? actorUserId,
        string actorType,
        string action,
        string entityType,
        Guid entityId,
        string reason,
        string? metadata);
}
