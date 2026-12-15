using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;

namespace PayLinkApi.Modules.AccountsWallet.Services;

// Implements customer payment blocking and unblocking with atomic audit logging.
public class SupportOperationsService : ISupportOperationsService
{
    private readonly PayLinkDbContext _db;
    private readonly IAuditLogService _auditLog;

    public SupportOperationsService(
        PayLinkDbContext db,
        IAuditLogService? auditLog = null)
    {
        _db = db;
        _auditLog = auditLog ?? new AuditLogService(db);
    }

    private static WalletResult<Guid> Success(Guid customerId)
    {
        return new(true, customerId, null, null);
    }

    private static WalletResult<Guid> Failure(string code, string message)
    {
        return new(false, Guid.Empty, code, message);
    }

    // Blocks a customer's ability to initiate payments and top-ups.
    public async Task<WalletResult<Guid>> BlockCustomerAsync(
        Guid customerId,
        Guid supportEmployeeId,
        string reason)
    {
        if (customerId == Guid.Empty ||
            supportEmployeeId == Guid.Empty ||
            string.IsNullOrWhiteSpace(reason))
        {
            return Failure(
                "INVALID_INPUT",
                "A valid customer, support employee, and block reason are required.");
        }

        reason = reason.Trim();

        // Confirms that the acting user has a support employee profile.
        bool supportExists = await _db.SupportEmployees
            .AnyAsync(s => s.UserId == supportEmployeeId);

        if (!supportExists)
        {
            return Failure(
                "SUPPORT_EMPLOYEE_NOT_FOUND",
                "Support employee does not exist.");
        }

        await using var transaction =
            await _db.Database.BeginTransactionAsync();

        // Locks the customer record to prevent simultaneous block operations.
        var customer = await _db.Customers
            .FromSqlInterpolated(
                $"SELECT * FROM customers WHERE user_id = {customerId} FOR UPDATE")
            .SingleOrDefaultAsync();

        if (customer == null)
        {
            return Failure(
                "CUSTOMER_NOT_FOUND",
                "Customer does not exist.");
        }

        if (!string.IsNullOrWhiteSpace(customer.ManualBlockReason))
        {
            return Failure(
                "ALREADY_BLOCKED",
                "Customer is already manually blocked.");
        }

        // Stores the manual restriction without disabling customer login.
        customer.ManualBlockReason = reason;

        // Records who blocked the customer and why.
        await _auditLog.LogAsync(
            supportEmployeeId,
            "SUPPORT",
            "CUSTOMER_PAYMENT_BLOCKED",
            "CUSTOMER",
            customerId,
            reason,
            JsonSerializer.Serialize(new
            {
                blockReason = reason
            }));

        await transaction.CommitAsync();

        return Success(customerId);
    }

    // Removes a customer's manual payment restriction.
    public async Task<WalletResult<Guid>> UnblockCustomerAsync(
        Guid customerId,
        Guid supportEmployeeId,
        string? reason)
    {
        if (customerId == Guid.Empty ||
            supportEmployeeId == Guid.Empty)
        {
            return Failure(
                "INVALID_INPUT",
                "A valid customer and support employee are required.");
        }

        reason = string.IsNullOrWhiteSpace(reason)
            ? null
            : reason.Trim();

        // Confirms that the acting user has a support employee profile.
        bool supportExists = await _db.SupportEmployees
            .AnyAsync(s => s.UserId == supportEmployeeId);

        if (!supportExists)
        {
            return Failure(
                "SUPPORT_EMPLOYEE_NOT_FOUND",
                "Support employee does not exist.");
        }

        await using var transaction =
            await _db.Database.BeginTransactionAsync();

        // Locks the customer record before removing the restriction.
        var customer = await _db.Customers
            .FromSqlInterpolated(
                $"SELECT * FROM customers WHERE user_id = {customerId} FOR UPDATE")
            .SingleOrDefaultAsync();

        if (customer == null)
        {
            return Failure(
                "CUSTOMER_NOT_FOUND",
                "Customer does not exist.");
        }

        if (string.IsNullOrWhiteSpace(customer.ManualBlockReason))
        {
            return Failure(
                "NOT_MANUALLY_BLOCKED",
                "Customer does not have a manual payment restriction.");
        }

        var previousBlockReason = customer.ManualBlockReason;

        // Removes only the manual restriction, not an automatic velocity block.
        customer.ManualBlockReason = null;

        // Records the support employee's unblocking action.
        await _auditLog.LogAsync(
            supportEmployeeId,
            "SUPPORT",
            "CUSTOMER_PAYMENT_UNBLOCKED",
            "CUSTOMER",
            customerId,
            reason ?? "Manual payment restriction removed by Support.",
            JsonSerializer.Serialize(new
            {
                previousBlockReason,
                unblockReason = reason
            }));

        await transaction.CommitAsync();

        return Success(customerId);
    }
}