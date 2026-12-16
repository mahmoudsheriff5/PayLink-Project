namespace PayLinkApi.Modules.BillerCatalog.DTOs;

public sealed record BillerSummaryDto(
    Guid Id,
    string Code,
    string Name,
    string Protocol,
    bool IsActive);

public sealed record BillerListResponseDto(
    IReadOnlyList<BillerSummaryDto> Billers,
    string? Message);

public sealed record BillerFieldDto(
    Guid Id,
    string FieldKey,
    string DisplayLabel,
    string DataType,
    string? ValidationRegex,
    bool IsRequired,
    int DisplayOrder);

public sealed record BillerServiceDetailDto(
    Guid Id,
    Guid BillerId,
    string Code,
    string Name,
    decimal MinAmount,
    decimal MaxAmount,
    bool IsActive,
    IReadOnlyList<BillerFieldDto> Fields);

public sealed record BillerDetailDto(
    Guid Id,
    string Code,
    string Name,
    string Protocol,
    string EndpointUrl,
    int TimeoutSeconds,
    string? AdapterConfigJson,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<BillerServiceDetailDto> Services);

public sealed record CreateBillerFieldRequestDto(
    string FieldKey,
    string DisplayLabel,
    string DataType,
    string? ValidationRegex,
    bool IsRequired,
    int DisplayOrder);

public sealed record CreateBillerServiceRequestDto(
    string Code,
    string Name,
    decimal MinAmount,
    decimal MaxAmount,
    bool IsActive = true,
    IReadOnlyList<CreateBillerFieldRequestDto>? Fields = null);

public sealed record CreateBillerRequestDto(
    string Code,
    string Name,
    string Protocol,
    string EndpointUrl,
    int TimeoutSeconds = 10,
    string? AdapterConfigJson = null,
    bool IsActive = true,
    IReadOnlyList<CreateBillerServiceRequestDto>? Services = null);

public sealed record UpdateBillerServiceRequestDto(
    Guid? Id,
    string Code,
    string Name,
    decimal MinAmount,
    decimal MaxAmount,
    bool IsActive,
    IReadOnlyList<CreateBillerFieldRequestDto>? Fields = null);

public sealed record UpdateBillerRequestDto(
    string Name,
    string Protocol,
    string EndpointUrl,
    int TimeoutSeconds,
    string? AdapterConfigJson,
    bool IsActive,
    IReadOnlyList<UpdateBillerServiceRequestDto>? Services = null);

public sealed record DisableBillerRequestDto(
    string? Reason = null,
    Guid? ServiceId = null);
