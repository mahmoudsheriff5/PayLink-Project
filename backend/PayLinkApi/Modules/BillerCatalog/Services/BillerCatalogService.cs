using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.BillerCatalog.DTOs;
using PayLinkApi.Modules.BillerCatalog.Entities;

namespace PayLinkApi.Modules.BillerCatalog.Services;

// Implements shared biller catalog lookups and audited admin biller/service management.
public sealed class BillerCatalogService : IBillerCatalogService
{
    private static readonly HashSet<string> AllowedProtocols = new(StringComparer.Ordinal)
    {
        "REST_SYNC",
        "SOAP_XML",
        "REST_ASYNC_CALLBACK",
        "BATCH_CSV"
    };

    private static readonly HashSet<string> AllowedDataTypes = new(StringComparer.Ordinal)
    {
        "STRING",
        "NUMBER",
        "ENUM"
    };

    private readonly PayLinkDbContext _db;
    private readonly IAuditLogService _auditLog;

    public BillerCatalogService(PayLinkDbContext db, IAuditLogService auditLog)
    {
        _db = db;
        _auditLog = auditLog;
    }

    public async Task<Guid?> GetBillerIdAsync(
        Guid serviceId,
        CancellationToken cancellationToken = default)
    {
        if (serviceId == Guid.Empty)
            return null;

        return await _db.BillerServices
            .AsNoTracking()
            .Where(service => service.Id == serviceId)
            .Select(service => (Guid?)service.BillerId)
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<BillerInfo?> GetBillerAsync(
        Guid billerId,
        CancellationToken cancellationToken = default)
    {
        if (billerId == Guid.Empty)
            return null;

        return await _db.Billers
            .AsNoTracking()
            .Where(biller => biller.Id == billerId)
            .Select(biller => new BillerInfo(
                biller.Id,
                biller.Code,
                biller.Name,
                biller.IsActive))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<BillerServiceInfo?> GetServiceAsync(
        Guid serviceId,
        CancellationToken cancellationToken = default)
    {
        if (serviceId == Guid.Empty)
            return null;

        return await _db.BillerServices
            .AsNoTracking()
            .Where(service => service.Id == serviceId)
            .Select(service => new BillerServiceInfo(
                service.BillerId,
                service.Biller.Code,
                service.Biller.Name,
                service.Id,
                service.Name,
                service.IsActive && service.Biller.IsActive))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BillerServiceInfo>> GetServicesAsync(
        IReadOnlyCollection<Guid> serviceIds,
        CancellationToken cancellationToken = default)
    {
        if (serviceIds == null || serviceIds.Count == 0)
            return Array.Empty<BillerServiceInfo>();

        var distinctIds = serviceIds
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();

        if (distinctIds.Length == 0)
            return Array.Empty<BillerServiceInfo>();

        return await _db.BillerServices
            .AsNoTracking()
            .Where(service => distinctIds.Contains(service.Id))
            .Select(service => new BillerServiceInfo(
                service.BillerId,
                service.Biller.Code,
                service.Biller.Name,
                service.Id,
                service.Name,
                service.IsActive && service.Biller.IsActive))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BillerSummaryDto>> GetActiveBillersAsync(
        CancellationToken cancellationToken = default)
    {
        return await _db.Billers
            .AsNoTracking()
            .Where(biller => biller.IsActive && biller.Services.Any(service => service.IsActive))
            .OrderBy(biller => biller.Name)
            .Select(biller => new BillerSummaryDto(
                biller.Id,
                biller.Code,
                biller.Name,
                biller.Protocol,
                biller.IsActive))
            .ToListAsync(cancellationToken);
    }

    public async Task<WalletResult<IReadOnlyList<BillerServiceDetailDto>>> GetActiveServicesByBillerAsync(
        Guid billerId,
        CancellationToken cancellationToken = default)
    {
        if (billerId == Guid.Empty)
            return Failure<IReadOnlyList<BillerServiceDetailDto>>("INVALID_INPUT", "Biller ID is required.");

        var biller = await _db.Billers
            .AsNoTracking()
            .Include(item => item.Services)
            .ThenInclude(service => service.Fields)
            .SingleOrDefaultAsync(item => item.Id == billerId, cancellationToken);

        if (biller == null)
            return Failure<IReadOnlyList<BillerServiceDetailDto>>("BILLER_NOT_FOUND", "Biller does not exist.");

        if (!biller.IsActive)
            return Failure<IReadOnlyList<BillerServiceDetailDto>>("BILLER_INACTIVE", "Biller is not active.");

        var activeServices = biller.Services
            .Where(service => service.IsActive)
            .OrderBy(service => service.Name)
            .Select(ToServiceDto)
            .ToArray();

        return Success<IReadOnlyList<BillerServiceDetailDto>>(activeServices);
    }

    public async Task<IReadOnlyDictionary<Guid, string>> GetFieldKeysByServiceAsync(
        Guid serviceId,
        CancellationToken cancellationToken = default)
    {
        if (serviceId == Guid.Empty)
            return new Dictionary<Guid, string>();

        return await _db.BillerServiceFields
            .AsNoTracking()
            .Where(field => field.ServiceId == serviceId)
            .ToDictionaryAsync(field => field.Id, field => field.FieldKey, cancellationToken);
    }

    public async Task<WalletResult<BillerDetailDto>> CreateBillerAsync(
        Guid adminId,
        CreateBillerRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (adminId == Guid.Empty || request == null)
            return Failure<BillerDetailDto>("INVALID_INPUT", "Admin ID and biller details are required.");

        var validationError = ValidateBillerPayload(
            request.Code,
            request.Name,
            request.Protocol,
            request.EndpointUrl,
            request.TimeoutSeconds,
            request.AdapterConfigJson);
        if (validationError != null)
            return Failure<BillerDetailDto>("INVALID_INPUT", validationError);

        if (request.Services != null)
        {
            var serviceValidationError = ValidateServicesPayload(
                request.Services.Select(item => (
                    item.Code,
                    item.Name,
                    item.MinAmount,
                    item.MaxAmount,
                    item.Fields)));
            if (serviceValidationError != null)
                return Failure<BillerDetailDto>("INVALID_INPUT", serviceValidationError);
        }

        if (!await AdminExistsAsync(adminId, cancellationToken))
            return Failure<BillerDetailDto>("ADMIN_NOT_FOUND", "Administrator does not exist.");

        string normalizedCode = request.Code.Trim().ToUpperInvariant();
        if (await _db.Billers.AnyAsync(item => item.Code == normalizedCode, cancellationToken))
            return Failure<BillerDetailDto>("BILLER_CODE_EXISTS", $"A biller with code '{normalizedCode}' already exists.");

        var now = DateTime.UtcNow;
        var biller = new Biller
        {
            Id = Guid.NewGuid(),
            Code = normalizedCode,
            Name = request.Name.Trim(),
            Protocol = request.Protocol.Trim().ToUpperInvariant(),
            EndpointUrl = request.EndpointUrl.Trim(),
            TimeoutSeconds = request.TimeoutSeconds,
            AdapterConfigJson = NormalizeJson(request.AdapterConfigJson),
            IsActive = request.IsActive,
            CreatedAt = now,
            UpdatedAt = now
        };

        if (request.Services != null)
        {
            foreach (var serviceRequest in request.Services)
            {
                var service = BuildServiceEntity(biller.Id, serviceRequest, now);
                biller.Services.Add(service);
            }
        }

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        _db.Billers.Add(biller);

        await _auditLog.LogAsync(
            adminId,
            "ADMIN",
            "BILLER_CREATED",
            "BILLER",
            biller.Id,
            "Admin created biller catalog entry.",
            JsonSerializer.Serialize(new
            {
                biller.Code,
                biller.Name,
                biller.Protocol,
                ServiceCount = biller.Services.Count
            }));

        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Success(ToDetailDto(biller));
    }

    public async Task<WalletResult<BillerDetailDto>> UpdateBillerAsync(
        Guid adminId,
        Guid billerId,
        UpdateBillerRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (adminId == Guid.Empty || billerId == Guid.Empty || request == null)
            return Failure<BillerDetailDto>("INVALID_INPUT", "Admin ID, biller ID, and updated details are required.");

        var validationError = ValidateBillerPayload(
            "PLACEHOLDER",
            request.Name,
            request.Protocol,
            request.EndpointUrl,
            request.TimeoutSeconds,
            request.AdapterConfigJson);
        if (validationError != null)
            return Failure<BillerDetailDto>("INVALID_INPUT", validationError);

        if (request.Services != null)
        {
            var serviceValidationError = ValidateServicesPayload(
                request.Services.Select(item => (
                    item.Code,
                    item.Name,
                    item.MinAmount,
                    item.MaxAmount,
                    item.Fields)));
            if (serviceValidationError != null)
                return Failure<BillerDetailDto>("INVALID_INPUT", serviceValidationError);
        }

        if (!await AdminExistsAsync(adminId, cancellationToken))
            return Failure<BillerDetailDto>("ADMIN_NOT_FOUND", "Administrator does not exist.");

        var biller = await _db.Billers
            .Include(item => item.Services)
            .ThenInclude(service => service.Fields)
            .SingleOrDefaultAsync(item => item.Id == billerId, cancellationToken);

        if (biller == null)
            return Failure<BillerDetailDto>("BILLER_NOT_FOUND", "Biller does not exist.");

        var now = DateTime.UtcNow;

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        biller.Name = request.Name.Trim();
        biller.Protocol = request.Protocol.Trim().ToUpperInvariant();
        biller.EndpointUrl = request.EndpointUrl.Trim();
        biller.TimeoutSeconds = request.TimeoutSeconds;
        biller.AdapterConfigJson = NormalizeJson(request.AdapterConfigJson);
        biller.IsActive = request.IsActive;
        biller.UpdatedAt = now;

        if (request.Services != null)
        {
            ApplyServiceUpdates(biller, request.Services, now);
        }

        await _auditLog.LogAsync(
            adminId,
            "ADMIN",
            "BILLER_UPDATED",
            "BILLER",
            biller.Id,
            "Admin updated biller catalog entry.",
            JsonSerializer.Serialize(new
            {
                biller.Code,
                biller.Name,
                biller.Protocol,
                biller.IsActive,
                ServiceCount = biller.Services.Count
            }));

        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Success(ToDetailDto(biller));
    }

    public async Task<WalletResult<BillerDetailDto>> DisableBillerAsync(
        Guid adminId,
        Guid billerId,
        DisableBillerRequestDto? request,
        CancellationToken cancellationToken = default)
    {
        if (adminId == Guid.Empty || billerId == Guid.Empty)
            return Failure<BillerDetailDto>("INVALID_INPUT", "Admin ID and biller ID are required.");

        if (!await AdminExistsAsync(adminId, cancellationToken))
            return Failure<BillerDetailDto>("ADMIN_NOT_FOUND", "Administrator does not exist.");

        var biller = await _db.Billers
            .Include(item => item.Services)
            .ThenInclude(service => service.Fields)
            .SingleOrDefaultAsync(item => item.Id == billerId, cancellationToken);

        if (biller == null)
            return Failure<BillerDetailDto>("BILLER_NOT_FOUND", "Biller does not exist.");

        Guid? targetServiceId = request?.ServiceId;
        string reason = string.IsNullOrWhiteSpace(request?.Reason)
            ? "Disabled by administrator."
            : request.Reason.Trim();

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        if (targetServiceId.HasValue)
        {
            var service = biller.Services.SingleOrDefault(item => item.Id == targetServiceId.Value);
            if (service == null)
                return Failure<BillerDetailDto>("SERVICE_NOT_FOUND", "The specified service does not belong to this biller.");

            service.IsActive = false;
            biller.UpdatedAt = DateTime.UtcNow;

            await _auditLog.LogAsync(
                adminId,
                "ADMIN",
                "BILLER_SERVICE_DISABLED",
                "BILLER_SERVICE",
                service.Id,
                reason,
                JsonSerializer.Serialize(new { billerId = biller.Id, serviceCode = service.Code }));
        }
        else
        {
            biller.IsActive = false;
            biller.UpdatedAt = DateTime.UtcNow;
            foreach (var service in biller.Services)
                service.IsActive = false;

            await _auditLog.LogAsync(
                adminId,
                "ADMIN",
                "BILLER_DISABLED",
                "BILLER",
                biller.Id,
                reason,
                JsonSerializer.Serialize(new { biller.Code }));
        }

        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Success(ToDetailDto(biller));
    }

    private Task<bool> AdminExistsAsync(Guid adminId, CancellationToken cancellationToken)
        => _db.Admins.AnyAsync(admin => admin.UserId == adminId, cancellationToken);

    private void ApplyServiceUpdates(
        Biller biller,
        IReadOnlyList<UpdateBillerServiceRequestDto> updates,
        DateTime now)
    {
        foreach (var serviceUpdate in updates)
        {
            string normalizedServiceCode = serviceUpdate.Code.Trim().ToUpperInvariant();
            var existing = serviceUpdate.Id.HasValue
                ? biller.Services.SingleOrDefault(item => item.Id == serviceUpdate.Id.Value)
                : biller.Services.SingleOrDefault(item => item.Code == normalizedServiceCode);

            if (existing == null)
            {
                var created = BuildServiceEntity(
                    biller.Id,
                    new CreateBillerServiceRequestDto(
                        serviceUpdate.Code,
                        serviceUpdate.Name,
                        serviceUpdate.MinAmount,
                        serviceUpdate.MaxAmount,
                        serviceUpdate.IsActive,
                        serviceUpdate.Fields),
                    now);
                biller.Services.Add(created);
                _db.BillerServices.Add(created);
                continue;
            }

            existing.Code = normalizedServiceCode;
            existing.Name = serviceUpdate.Name.Trim();
            existing.MinAmount = RoundMoney(serviceUpdate.MinAmount);
            existing.MaxAmount = RoundMoney(serviceUpdate.MaxAmount);
            existing.IsActive = serviceUpdate.IsActive;

            if (serviceUpdate.Fields == null)
                continue;

            var incomingByKey = serviceUpdate.Fields
                .ToDictionary(f => f.FieldKey.Trim().ToLowerInvariant(), StringComparer.Ordinal);

            foreach (var existingField in existing.Fields.ToList())
            {
                if (!incomingByKey.ContainsKey(existingField.FieldKey))
                {
                    existing.Fields.Remove(existingField);
                    _db.BillerServiceFields.Remove(existingField);
                }
            }

            foreach (var fieldRequest in serviceUpdate.Fields)
            {
                string key = fieldRequest.FieldKey.Trim().ToLowerInvariant();
                var existingField = existing.Fields.SingleOrDefault(f => f.FieldKey == key);
                if (existingField == null)
                {
                    var createdField = BuildFieldEntity(existing.Id, fieldRequest);
                    existing.Fields.Add(createdField);
                    _db.BillerServiceFields.Add(createdField);
                }
                else
                {
                    existingField.DisplayLabel = fieldRequest.DisplayLabel.Trim();
                    existingField.DataType = fieldRequest.DataType.Trim().ToUpperInvariant();
                    existingField.ValidationRegex = string.IsNullOrWhiteSpace(fieldRequest.ValidationRegex)
                        ? null
                        : fieldRequest.ValidationRegex.Trim();
                    existingField.IsRequired = fieldRequest.IsRequired;
                    existingField.DisplayOrder = fieldRequest.DisplayOrder;
                }
            }
        }
    }

    private static BillerService BuildServiceEntity(
        Guid billerId,
        CreateBillerServiceRequestDto request,
        DateTime now)
    {
        var service = new BillerService
        {
            Id = Guid.NewGuid(),
            BillerId = billerId,
            Code = request.Code.Trim().ToUpperInvariant(),
            Name = request.Name.Trim(),
            MinAmount = RoundMoney(request.MinAmount),
            MaxAmount = RoundMoney(request.MaxAmount),
            IsActive = request.IsActive,
            CreatedAt = now
        };

        if (request.Fields != null)
        {
            foreach (var field in request.Fields)
                service.Fields.Add(BuildFieldEntity(service.Id, field));
        }

        return service;
    }

    private static BillerServiceField BuildFieldEntity(
        Guid serviceId,
        CreateBillerFieldRequestDto request)
        => new()
        {
            Id = Guid.NewGuid(),
            ServiceId = serviceId,
            FieldKey = request.FieldKey.Trim().ToLowerInvariant(),
            DisplayLabel = request.DisplayLabel.Trim(),
            DataType = request.DataType.Trim().ToUpperInvariant(),
            ValidationRegex = string.IsNullOrWhiteSpace(request.ValidationRegex)
                ? null
                : request.ValidationRegex.Trim(),
            IsRequired = request.IsRequired,
            DisplayOrder = request.DisplayOrder
        };

    private static string? ValidateBillerPayload(
        string code,
        string name,
        string protocol,
        string endpointUrl,
        int timeoutSeconds,
        string? adapterConfigJson)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Trim().Length > 50)
            return "Biller code is required and must be 50 characters or fewer.";

        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 150)
            return "Biller name is required and must be 150 characters or fewer.";

        string normalizedProtocol = protocol?.Trim().ToUpperInvariant() ?? string.Empty;
        if (!AllowedProtocols.Contains(normalizedProtocol))
            return "Protocol must be one of: REST_SYNC, SOAP_XML, REST_ASYNC_CALLBACK, BATCH_CSV.";

        if (string.IsNullOrWhiteSpace(endpointUrl) ||
            endpointUrl.Trim().Length > 255 ||
            !Uri.TryCreate(endpointUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return "EndpointUrl must be a valid HTTP or HTTPS URL.";
        }

        if (timeoutSeconds is < 1 or > 120)
            return "TimeoutSeconds must be between 1 and 120.";

        if (!string.IsNullOrWhiteSpace(adapterConfigJson))
        {
            try
            {
                using var _ = JsonDocument.Parse(adapterConfigJson);
            }
            catch (JsonException)
            {
                return "AdapterConfigJson must be valid JSON.";
            }
        }

        return null;
    }

    private static string? ValidateServicesPayload(
        IEnumerable<(
            string Code,
            string Name,
            decimal MinAmount,
            decimal MaxAmount,
            IReadOnlyList<CreateBillerFieldRequestDto>? Fields)> services)
    {
        var seenServiceCodes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var service in services)
        {
            if (string.IsNullOrWhiteSpace(service.Code) || service.Code.Trim().Length > 50)
                return "Service code is required and must be 50 characters or fewer.";

            string normalizedCode = service.Code.Trim().ToUpperInvariant();
            if (!seenServiceCodes.Add(normalizedCode))
                return $"Duplicate service code '{normalizedCode}' in request.";

            if (string.IsNullOrWhiteSpace(service.Name) || service.Name.Trim().Length > 150)
                return "Service name is required and must be 150 characters or fewer.";

            if (service.MinAmount <= 0m || service.MaxAmount < service.MinAmount)
                return "Service amount bounds must satisfy 0 < MinAmount <= MaxAmount.";

            if (service.Fields == null)
                continue;

            var seenFieldKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in service.Fields)
            {
                if (string.IsNullOrWhiteSpace(field.FieldKey) || field.FieldKey.Trim().Length > 50)
                    return "FieldKey is required and must be 50 characters or fewer.";

                string normalizedKey = field.FieldKey.Trim().ToLowerInvariant();
                if (!seenFieldKeys.Add(normalizedKey))
                    return $"Duplicate field key '{normalizedKey}' in service '{normalizedCode}'.";

                if (string.IsNullOrWhiteSpace(field.DisplayLabel) || field.DisplayLabel.Trim().Length > 100)
                    return "DisplayLabel is required and must be 100 characters or fewer.";

                string normalizedType = field.DataType?.Trim().ToUpperInvariant() ?? string.Empty;
                if (!AllowedDataTypes.Contains(normalizedType))
                    return "Field DataType must be STRING, NUMBER, or ENUM.";

                if (!string.IsNullOrWhiteSpace(field.ValidationRegex))
                {
                    if (field.ValidationRegex.Trim().Length > 255)
                        return "ValidationRegex must be 255 characters or fewer.";
                    try
                    {
                        _ = new Regex(field.ValidationRegex.Trim());
                    }
                    catch (ArgumentException)
                    {
                        return $"ValidationRegex for '{normalizedKey}' is not a valid regular expression.";
                    }
                }
            }
        }

        return null;
    }

    private static string? NormalizeJson(string? json)
        => string.IsNullOrWhiteSpace(json) ? null : json.Trim();

    private static decimal RoundMoney(decimal amount)
        => Math.Round(amount, 2, MidpointRounding.AwayFromZero);

    private static BillerServiceDetailDto ToServiceDto(BillerService service)
        => new(
            service.Id,
            service.BillerId,
            service.Code,
            service.Name,
            service.MinAmount,
            service.MaxAmount,
            service.IsActive,
            service.Fields
                .OrderBy(field => field.DisplayOrder)
                .ThenBy(field => field.FieldKey)
                .Select(field => new BillerFieldDto(
                    field.Id,
                    field.FieldKey,
                    field.DisplayLabel,
                    field.DataType,
                    field.ValidationRegex,
                    field.IsRequired,
                    field.DisplayOrder))
                .ToArray());

    private static BillerDetailDto ToDetailDto(Biller biller)
        => new(
            biller.Id,
            biller.Code,
            biller.Name,
            biller.Protocol,
            biller.EndpointUrl,
            biller.TimeoutSeconds,
            biller.AdapterConfigJson,
            biller.IsActive,
            new DateTimeOffset(biller.CreatedAt, TimeSpan.Zero),
            new DateTimeOffset(biller.UpdatedAt, TimeSpan.Zero),
            biller.Services
                .OrderBy(service => service.Name)
                .Select(ToServiceDto)
                .ToArray());

    private static WalletResult<T> Success<T>(T data)
        => new(true, data, null, null);

    private static WalletResult<T> Failure<T>(string code, string message)
        => new(false, default, code, message);
}
