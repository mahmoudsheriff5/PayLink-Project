using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;

namespace PayLinkApi.Modules.FraudChecks.Handlers;

// Applies the rolling-window attempt limit and persists temporary velocity blocks.
public sealed class VelocityCheckHandler : FraudCheckHandler
{
    private readonly IAuditLogService _auditLog;

    public VelocityCheckHandler(IAuditLogService auditLog) => _auditLog = auditLog;

    public override async Task<FraudCheckResult> HandleAsync(FraudCheckContext context)
    {
        var limits = context.Limits!;
        var windowStart = context.NowUtc.AddSeconds(-limits.VelocityWindowSec);
        var attemptCount = await context.DbContext.AuditLogs.CountAsync(log =>
            log.ActorUserId == context.CustomerId && log.ActorType == "CUSTOMER" &&
            log.EntityType == "CUSTOMER" && log.EntityId == context.CustomerId &&
            log.Action == "PAYMENT_ATTEMPT" && log.OccurredAt >= windowStart &&
            log.OccurredAt <= context.NowUtc);

        if (attemptCount > limits.VelocityMaxCount)
        {
            var blockedUntil = context.NowUtc.AddMinutes(limits.VelocityBlockMin);
            context.Customer.VelocityBlockedUntil = blockedUntil;

            await _auditLog.LogAsync(null, "SYSTEM", "VELOCITY_BLOCKED", "CUSTOMER",
                context.CustomerId, "Customer exceeded the configured payment attempt limit.",
                JsonSerializer.Serialize(new
                {
                    attemptCount,
                    limits.VelocityMaxCount,
                    limits.VelocityWindowSec,
                    blockedUntil
                }));

            return new FraudCheckResult(false, "VELOCITY_LIMIT_EXCEEDED");
        }

        return await base.HandleAsync(context);
    }
}
