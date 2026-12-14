using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.FraudChecks.DTOs;
using PayLinkApi.Modules.FraudChecks.Entities;

namespace PayLinkApi.Modules.FraudChecks.Services;

// Implements administrator system-limit management with validation and transactional audit logging.
public sealed class AdminSystemLimitsService : IAdminSystemLimitsService
{
    private readonly PayLinkDbContext _db;
    private readonly IAuditLogService _auditLog;

    private const decimal MaxMoneyValue = 9_999_999_999.99m;

    public AdminSystemLimitsService(
        PayLinkDbContext db,
        IAuditLogService? auditLog = null)
    {
        _db = db;
        _auditLog = auditLog ?? new AuditLogService(db);
    }

    // Creates a successful service result.
    private static WalletResult<T> Success<T>(T data)
    {
        return new(true, data, null, null);
    }

    // Creates a failed service result.
    private static WalletResult<T> Failure<T>(
        string code,
        string message)
    {
        return new(false, default, code, message);
    }

    // Returns all existing configurations ordered by verification level.
    public async Task<WalletResult<List<SystemLimitConfigDto>>> GetAllAsync(
        Guid adminId)
    {
        if (adminId == Guid.Empty)
        {
            return Failure<List<SystemLimitConfigDto>>(
                "INVALID_ADMIN_ID",
                "A valid administrator ID is required.");
        }

        // Confirms that the authenticated user has an administrator profile.
        bool adminExists = await _db.Admins
            .AnyAsync(admin => admin.UserId == adminId);

        if (!adminExists)
        {
            return Failure<List<SystemLimitConfigDto>>(
                "ADMIN_NOT_FOUND",
                "Administrator profile does not exist.");
        }

        var configs = await _db.SystemLimitConfigs
            .AsNoTracking()
            .OrderBy(config => config.VerificationLevel)
            .ToListAsync();

        var result = configs
            .Select(ToDto)
            .ToList();

        return Success(result);
    }

    // Updates an existing verification-level configuration and records the change.
    public async Task<WalletResult<SystemLimitConfigDto>> UpdateAsync(
        Guid adminId,
        UpdateSystemLimitsRequest request)
    {
        if (adminId == Guid.Empty)
        {
            return Failure<SystemLimitConfigDto>(
                "INVALID_ADMIN_ID",
                "A valid administrator ID is required.");
        }

        // Validates and normalizes the submitted configuration before accessing the database.
        if (!TryValidateRequest(
            request,
            out string verificationLevel,
            out string validationMessage))
        {
            return Failure<SystemLimitConfigDto>(
                "INVALID_INPUT",
                validationMessage);
        }

        // Confirms that the acting user has an administrator profile.
        bool adminExists = await _db.Admins
            .AnyAsync(admin => admin.UserId == adminId);

        if (!adminExists)
        {
            return Failure<SystemLimitConfigDto>(
                "ADMIN_NOT_FOUND",
                "Administrator profile does not exist.");
        }

        // Keeps the configuration update and its audit record atomic.
        await using var transaction =
            await _db.Database.BeginTransactionAsync();

        // Locks the selected configuration to prevent simultaneous updates.
        var config = await _db.SystemLimitConfigs
            .FromSqlInterpolated(
                $"SELECT * FROM system_limit_configs WHERE verification_level = {verificationLevel} FOR UPDATE")
            .SingleOrDefaultAsync();

        if (config == null)
        {
            await transaction.RollbackAsync();

            return Failure<SystemLimitConfigDto>(
                "SYSTEM_LIMIT_CONFIG_NOT_FOUND",
                "No configuration exists for this verification level.");
        }

        var now = DateTime.UtcNow;

        // Saves the previous values so the audit log can show exactly what changed.
        var oldValues = new
        {
            config.SingleTxMinEgp,
            config.SingleTxMaxEgp,
            config.DailyLimitEgp,
            config.VelocityMaxCount,
            config.VelocityWindowSec,
            config.VelocityBlockMin
        };

        // Applies the new limits to the existing configuration.
        config.SingleTxMinEgp = request.SingleTxMinEgp;
        config.SingleTxMaxEgp = request.SingleTxMaxEgp;
        config.DailyLimitEgp = request.DailyLimitEgp;

        config.VelocityMaxCount = request.VelocityMaxCount;
        config.VelocityWindowSec = request.VelocityWindowSec;
        config.VelocityBlockMin = request.VelocityBlockMin;

        config.UpdatedAt = now;

        var newValues = new
        {
            config.SingleTxMinEgp,
            config.SingleTxMaxEgp,
            config.DailyLimitEgp,
            config.VelocityMaxCount,
            config.VelocityWindowSec,
            config.VelocityBlockMin
        };

        // Records the administrator's configuration change and its before/after values.
        await _auditLog.LogAsync(
            adminId,
            "ADMIN",
            "SYSTEM_LIMITS_UPDATED",
            "SYSTEM_LIMIT_CONFIG",
            config.Id,
            "Administrator updated system payment limits.",
            JsonSerializer.Serialize(new
            {
                verificationLevel,
                oldValues,
                newValues
            }));

        // The configuration and audit record are saved in the same transaction.
        await transaction.CommitAsync();

        return Success(ToDto(config));
    }

    // Validates all submitted values and normalizes the verification level.
    private static bool TryValidateRequest(
        UpdateSystemLimitsRequest request,
        out string verificationLevel,
        out string errorMessage)
    {
        verificationLevel = string.Empty;
        errorMessage = string.Empty;

        if (request == null)
        {
            errorMessage = "A configuration request is required.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(request.VerificationLevel))
        {
            errorMessage = "Verification level is required.";
            return false;
        }

        verificationLevel = request.VerificationLevel
            .Trim()
            .ToUpperInvariant();

        if (verificationLevel.Length > 20)
        {
            errorMessage = "Verification level cannot exceed 20 characters.";
            return false;
        }

        // Checks that monetary values fit the database precision of decimal(12,2).
        if (!IsValidMoney(request.SingleTxMinEgp) ||
            !IsValidMoney(request.SingleTxMaxEgp) ||
            !IsValidMoney(request.DailyLimitEgp))
        {
            errorMessage =
                "Monetary values must be non-negative, have at most two decimal places, and fit the database range.";

            return false;
        }

        if (request.SingleTxMinEgp < 0)
        {
            errorMessage = "Minimum transaction amount cannot be negative.";
            return false;
        }

        if (request.SingleTxMaxEgp <= request.SingleTxMinEgp)
        {
            errorMessage =
                "Maximum transaction amount must be greater than the minimum.";

            return false;
        }

        if (request.DailyLimitEgp <= 0)
        {
            errorMessage = "Daily limit must be greater than zero.";
            return false;
        }

        if (request.VelocityMaxCount <= 0)
        {
            errorMessage = "Velocity maximum count must be greater than zero.";
            return false;
        }

        if (request.VelocityWindowSec <= 0)
        {
            errorMessage = "Velocity window must be greater than zero.";
            return false;
        }

        if (request.VelocityBlockMin <= 0)
        {
            errorMessage = "Velocity block duration must be greater than zero.";
            return false;
        }

        return true;
    }

    // Ensures monetary values fit the existing database column precision.
    private static bool IsValidMoney(decimal value)
    {
        return value >= 0 &&
               value <= MaxMoneyValue &&
               decimal.Round(value, 2) == value;
    }

    // Converts the database entity into the API response DTO.
    private static SystemLimitConfigDto ToDto(SystemLimitConfig config)
    {
        return new SystemLimitConfigDto(
            config.Id,
            config.VerificationLevel,
            config.SingleTxMinEgp,
            config.SingleTxMaxEgp,
            config.DailyLimitEgp,
            config.VelocityMaxCount,
            config.VelocityWindowSec,
            config.VelocityBlockMin,
            config.UpdatedAt
        );
    }
}