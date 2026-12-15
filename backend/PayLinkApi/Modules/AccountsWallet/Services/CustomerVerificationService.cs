using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;

namespace PayLinkApi.Modules.AccountsWallet.Services;

// Automatically verifies customers who meet the account-age and payment requirements.
public class CustomerVerificationService : ICustomerVerificationService
{
    private readonly PayLinkDbContext _db;
    private readonly IPaymentHistoryService _paymentHistory;
    private readonly IAuditLogService _auditLog;

    public CustomerVerificationService(
        PayLinkDbContext db,
        IPaymentHistoryService paymentHistory,
        IAuditLogService? auditLog = null)
    {
        _db = db;
        _paymentHistory = paymentHistory;
        _auditLog = auditLog ?? new AuditLogService(db);
    }

    private static WalletResult<decimal> Success(decimal dailyLimit)
        => new(true, dailyLimit, null, null);

    private static WalletResult<decimal> Failure(string code, string message)
        => new(false, 0m, code, message);

    public async Task<WalletResult<decimal>> UpgradeAsync(Guid customerId)
    {
        if (customerId == Guid.Empty)
            return Failure("INVALID_CUSTOMER_ID", "Invalid customer ID.");

        await using var transaction =
            await _db.Database.BeginTransactionAsync();

        // Lock the customer row so two simultaneous upgrade requests cannot upgrade twice.
        var customers = await _db.Customers
            .FromSqlInterpolated(
                $"SELECT * FROM customers WHERE user_id = {customerId} FOR UPDATE")
            .ToListAsync();

        var customer = customers.SingleOrDefault();

        if (customer == null)
            return Failure("CUSTOMER_NOT_FOUND", "Customer does not exist.");

        if (customer.VerificationLevel == "VERIFIED")
            return Failure(
                "ALREADY_VERIFIED",
                "Your account is already verified.");

        if (customer.VerificationLevel != "BASIC")
            return Failure(
                "INVALID_VERIFICATION_LEVEL",
                "Only BASIC accounts can request verification.");

        var user = await _db.Users
            .FirstOrDefaultAsync(u => u.Id == customerId);

        if (user == null)
            return Failure("USER_NOT_FOUND", "Customer user record does not exist.");

        var now = DateTime.UtcNow;

        // Check that the customer account has existed for at least 30 days.
        if (user.CreatedAt > now.AddDays(-30))
            return Failure(
                "INSUFFICIENT_ACCOUNT_AGE",
                "Your account must be registered for at least 30 days.");

        // Only completed payments should be counted by the payment history service.
        int completedPayments =
            await _paymentHistory.GetCompletedPaymentCountAsync(customerId);

        if (completedPayments < 7)
            return Failure(
                "INSUFFICIENT_COMPLETED_PAYMENTS",
                "You must complete at least 7 payments to become verified.");

        // Retrieve the existing VERIFIED daily limit instead of hardcoding it.
        var verifiedConfig = await _db.SystemLimitConfigs
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.VerificationLevel == "VERIFIED");

        if (verifiedConfig == null)
            return Failure(
                "VERIFICATION_CONFIG_NOT_FOUND",
                "The VERIFIED account configuration is missing.");

        // Upgrade the customer and update the user timestamp.
        customer.VerificationLevel = "VERIFIED";
        user.UpdatedAt = now;

        // Records the automatic verification through the shared audit service.
        await _auditLog.LogAsync(
            null,
            "SYSTEM_AUTO_VERIFY",
            "CUSTOMER_VERIFICATION_UPGRADED",
            "CUSTOMER",
            customerId,
            "Customer met all automatic verification requirements.",
            JsonSerializer.Serialize(new
            {
                previousLevel = "BASIC",
                newLevel = "VERIFIED",
                completedPayments,
                accountCreatedAt = user.CreatedAt,
                newDailyLimitEgp = verifiedConfig.DailyLimitEgp
            }));

        await transaction.CommitAsync();

        return Success(verifiedConfig.DailyLimitEgp);
    }
}