using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.FeesCommissions.DTOs;
using PayLinkApi.Modules.FeesCommissions.Entities;

namespace PayLinkApi.Modules.FeesCommissions.Services;

public sealed class FeeConfigurationService : IFeeConfigurationService
{
    private readonly PayLinkDbContext _db;
    private readonly IAuditLogService _auditLog;
    private readonly IBillerCatalog _catalog;

    public FeeConfigurationService(
        PayLinkDbContext db,
        IAuditLogService auditLog,
        IBillerCatalog catalog)
    {
        _db = db;
        _auditLog = auditLog;
        _catalog = catalog;
    }

    public async Task<WalletResult<PromotionResponseDto>> GetPromotionAsync(
        Guid adminId,
        Guid promotionId,
        CancellationToken cancellationToken = default)
    {
        if (adminId == Guid.Empty || promotionId == Guid.Empty)
            return Failure<PromotionResponseDto>("INVALID_INPUT", "Admin and promotion IDs are required.");

        bool adminExists = await _db.Admins.AnyAsync(admin => admin.UserId == adminId, cancellationToken);
        if (!adminExists)
            return Failure<PromotionResponseDto>("ADMIN_NOT_FOUND", "Administrator does not exist.");

        var promotion = await _db.Promotions
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == promotionId, cancellationToken);
        if (promotion == null)
            return Failure<PromotionResponseDto>("PROMOTION_NOT_FOUND", "Promotion does not exist.");

        return Success(new PromotionResponseDto(
            promotion.Id,
            promotion.BillerId,
            promotion.Name,
            new DateTimeOffset(promotion.StartsAt, TimeSpan.Zero),
            new DateTimeOffset(promotion.EndsAt, TimeSpan.Zero),
            promotion.IsActive));
    }

    public async Task<WalletResult<FeeRuleResponseDto>> UpdateFeeRuleAsync(
        Guid adminId,
        Guid serviceId,
        UpdateFeeRuleRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (adminId == Guid.Empty || serviceId == Guid.Empty || request == null)
            return Failure<FeeRuleResponseDto>("INVALID_INPUT", "Admin, service, and fee rule are required.");

        string feeType = request.FeeType.Trim().ToUpperInvariant();
        if (!IsValidRule(feeType, request))
            return Failure<FeeRuleResponseDto>("INVALID_FEE_RULE", "Fee rule parameters are invalid.");

        bool adminExists = await _db.Admins.AnyAsync(admin => admin.UserId == adminId, cancellationToken);
        if (!adminExists)
            return Failure<FeeRuleResponseDto>("ADMIN_NOT_FOUND", "Administrator does not exist.");

        var service = await _catalog.GetServiceAsync(serviceId, cancellationToken);
        if (service == null)
            return Failure<FeeRuleResponseDto>("SERVICE_NOT_FOUND", "Service does not exist.");
        if (!service.IsActive)
            return Failure<FeeRuleResponseDto>("SERVICE_INACTIVE", "Service is not active.");

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        var oldRules = await _db.FeeRules
            .Where(rule => rule.ServiceId == serviceId && rule.IsActive)
            .ToListAsync(cancellationToken);
        foreach (var oldRule in oldRules)
            oldRule.IsActive = false;

        var now = DateTime.UtcNow;
        var rule = new FeeRule
        {
            Id = Guid.NewGuid(),
            ServiceId = serviceId,
            FeeType = feeType,
            FixedAmount = Normalize(request.FixedAmount),
            PercentageRate = request.PercentageRate,
            MinFee = Normalize(request.MinFee),
            TierThreshold = Normalize(request.TierThreshold),
            TierLowFee = Normalize(request.TierLowFee),
            TierHighFee = Normalize(request.TierHighFee),
            IsActive = true,
            UpdatedAt = now
        };
        _db.FeeRules.Add(rule);

        await _auditLog.LogAsync(
            adminId,
            "ADMIN",
            "FEE_RULE_UPDATED",
            "FEE_RULE",
            rule.Id,
            "Service fee rule updated.",
            JsonSerializer.Serialize(new { serviceId, feeType }));

        await transaction.CommitAsync(cancellationToken);
        return Success(ToResponse(rule));
    }

    public async Task<WalletResult<PromotionResponseDto>> CreatePromotionAsync(
        Guid adminId,
        CreatePromotionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (adminId == Guid.Empty ||
            request == null ||
            request.BillerId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.Name) ||
            request.Name.Trim().Length > 150 ||
            request.StartsAt > request.EndsAt)
        {
            return Failure<PromotionResponseDto>("INVALID_INPUT", "Promotion data is invalid.");
        }

        bool adminExists = await _db.Admins.AnyAsync(admin => admin.UserId == adminId, cancellationToken);
        if (!adminExists)
            return Failure<PromotionResponseDto>("ADMIN_NOT_FOUND", "Administrator does not exist.");

        var biller = await _catalog.GetBillerAsync(request.BillerId, cancellationToken);
        if (biller == null)
            return Failure<PromotionResponseDto>("BILLER_NOT_FOUND", "Biller does not exist.");
        if (!biller.IsActive)
            return Failure<PromotionResponseDto>("BILLER_INACTIVE", "Biller is not active.");

        var promotion = new Promotion
        {
            Id = Guid.NewGuid(),
            BillerId = request.BillerId,
            Name = request.Name.Trim(),
            StartsAt = request.StartsAt.UtcDateTime,
            EndsAt = request.EndsAt.UtcDateTime,
            IsActive = request.IsActive
        };

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        _db.Promotions.Add(promotion);
        await _auditLog.LogAsync(
            adminId,
            "ADMIN",
            "PROMOTION_CREATED",
            "PROMOTION",
            promotion.Id,
            "Fee-waiver promotion created.",
            JsonSerializer.Serialize(new
            {
                promotion.BillerId,
                promotion.Name,
                promotion.StartsAt,
                promotion.EndsAt,
                promotion.IsActive
            }));

        await transaction.CommitAsync(cancellationToken);
        return Success(new PromotionResponseDto(
            promotion.Id,
            promotion.BillerId,
            promotion.Name,
            new DateTimeOffset(promotion.StartsAt, TimeSpan.Zero),
            new DateTimeOffset(promotion.EndsAt, TimeSpan.Zero),
            promotion.IsActive));
    }

    private static bool IsValidRule(string feeType, UpdateFeeRuleRequestDto request)
    {
        bool noNegativeMoney =
            IsNonNegative(request.FixedAmount) &&
            IsNonNegative(request.MinFee) &&
            IsNonNegative(request.TierThreshold) &&
            IsNonNegative(request.TierLowFee) &&
            IsNonNegative(request.TierHighFee);
        if (!noNegativeMoney)
            return false;

        return feeType switch
        {
            "FIXED" =>
                request.FixedAmount.HasValue &&
                request.PercentageRate == null &&
                request.MinFee == null &&
                request.TierThreshold == null &&
                request.TierLowFee == null &&
                request.TierHighFee == null,
            "PERCENTAGE" =>
                request.PercentageRate is > 0m and <= 1m &&
                request.FixedAmount == null &&
                request.TierThreshold == null &&
                request.TierLowFee == null &&
                request.TierHighFee == null,
            "TIERED" =>
                request.TierThreshold is > 0m &&
                request.TierLowFee.HasValue &&
                request.TierHighFee.HasValue &&
                request.FixedAmount == null &&
                request.PercentageRate == null &&
                request.MinFee == null,
            _ => false
        };
    }

    private static bool IsNonNegative(decimal? value)
        => !value.HasValue || value.Value >= 0m;

    private static decimal? Normalize(decimal? value)
        => value.HasValue
            ? Math.Round(value.Value, 2, MidpointRounding.AwayFromZero)
            : null;

    private static FeeRuleResponseDto ToResponse(FeeRule rule)
        => new(
            rule.Id,
            rule.ServiceId,
            rule.FeeType,
            rule.FixedAmount,
            rule.PercentageRate,
            rule.MinFee,
            rule.TierThreshold,
            rule.TierLowFee,
            rule.TierHighFee,
            rule.IsActive,
            new DateTimeOffset(rule.UpdatedAt, TimeSpan.Zero));

    private static WalletResult<T> Success<T>(T data)
        => new(true, data, null, null);

    private static WalletResult<T> Failure<T>(string code, string message)
        => new(false, default, code, message);
}
