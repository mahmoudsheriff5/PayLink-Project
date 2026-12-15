using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Modules.FraudChecks.Handlers;

namespace PayLinkApi.Modules.FraudChecks.Services;

// Orchestrates fraud rules through the Chain of Responsibility pattern.
public sealed class FraudCheckService : IFraudCheckService
{
    private readonly PayLinkDbContext _dbContext;
    private readonly IAuditLogService _auditLog;

    public FraudCheckService(PayLinkDbContext dbContext, IAuditLogService? auditLog = null)
    {
        _dbContext = dbContext;
        _auditLog = auditLog ?? new AuditLogService(dbContext);
    }

    public async Task<FraudCheckResult> EvaluateAsync(Guid customerId, decimal totalAmount)
    {
        if (customerId == Guid.Empty)
            return new FraudCheckResult(false, "INVALID_CUSTOMER_ID");
        if (totalAmount <= 0)
            return new FraudCheckResult(false, "INVALID_AMOUNT");

        // The row lock serializes evaluations for this customer, including velocity counting.
        await using var transaction = await _dbContext.Database.BeginTransactionAsync();
        var customer = await _dbContext.Customers
            .FromSqlInterpolated($"SELECT * FROM customers WHERE user_id = {customerId} FOR UPDATE")
            .SingleOrDefaultAsync();

        if (customer == null)
        {
            await transaction.RollbackAsync();
            return new FraudCheckResult(false, "CUSTOMER_NOT_FOUND");
        }

        // Load the shared identity status used by the first chain handler.
        customer.User = await _dbContext.Users.SingleAsync(user => user.Id == customerId);

        // Record every validly-shaped initiated attempt before the velocity handler counts it.
        await _auditLog.LogAsync(customerId, "CUSTOMER", "PAYMENT_ATTEMPT", "CUSTOMER",
            customerId, "Customer initiated a payment attempt.",
            JsonSerializer.Serialize(new { totalAmount, currency = "EGP" }));

        var context = new FraudCheckContext
        {
            DbContext = _dbContext,
            Customer = customer,
            CustomerId = customerId,
            TotalAmount = totalAmount,
            NowUtc = DateTime.UtcNow
        };

        IFraudCheckHandler chain = new AccountBlockCheckHandler();
        chain.SetNext(new SinglePaymentLimitHandler())
             .SetNext(new DailyLimitHandler())
             .SetNext(new VelocityCheckHandler(_auditLog));

        var result = await chain.HandleAsync(context);
        await transaction.CommitAsync();
        return result;
    }
}
