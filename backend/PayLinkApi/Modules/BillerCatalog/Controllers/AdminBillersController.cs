using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PayLinkApi.Modules.BillerCatalog.DTOs;
using PayLinkApi.Modules.BillerCatalog.Services;

namespace PayLinkApi.Modules.BillerCatalog.Controllers;

[ApiController]
[Route("api/admin/billers")]
[Authorize(Roles = "ADMIN")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public sealed class AdminBillersController : ControllerBase
{
    private readonly IBillerCatalogService _catalogService;

    public AdminBillersController(IBillerCatalogService catalogService)
    {
        _catalogService = catalogService;
    }

    /// <summary>Creates a new biller with optional services and required input fields.</summary>
    /// <param name="request">Biller, protocol, service, and input-field configuration.</param>
    /// <param name="cancellationToken">Token used to cancel the request.</param>
    /// <response code="201">Creates and returns the biller catalog entry.</response>
    /// <response code="400">The biller or service configuration is invalid.</response>
    /// <response code="403">The authenticated user is not an administrator.</response>
    /// <response code="409">A biller with the supplied code already exists.</response>
    [HttpPost]
    [ProducesResponseType<BillerDetailDto>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateBiller(
        [FromBody] CreateBillerRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst("admin_id")?.Value, out var adminId))
            return Forbid();

        var result = await _catalogService.CreateBillerAsync(adminId, request, cancellationToken);
        if (result.IsSuccess)
        {
            var created = result.Data!;
            return Created($"/api/billers/{created.Id}/services", created);
        }

        return MapAdminFailure(result.ErrorCode, result.ErrorMessage);
    }

    /// <summary>Updates an existing biller and optionally adds or updates its services and fields.</summary>
    /// <param name="id">The biller identifier.</param>
    /// <param name="request">Updated biller and service configuration.</param>
    /// <param name="cancellationToken">Token used to cancel the request.</param>
    /// <response code="200">Returns the updated biller catalog entry.</response>
    /// <response code="400">The updated configuration is invalid.</response>
    /// <response code="403">The authenticated user is not an administrator.</response>
    /// <response code="404">The biller does not exist.</response>
    [HttpPut("{id:guid}")]
    [ProducesResponseType<BillerDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateBiller(
        Guid id,
        [FromBody] UpdateBillerRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst("admin_id")?.Value, out var adminId))
            return Forbid();

        var result = await _catalogService.UpdateBillerAsync(adminId, id, request, cancellationToken);
        if (result.IsSuccess)
            return Ok(result.Data);

        return MapAdminFailure(result.ErrorCode, result.ErrorMessage);
    }

    /// <summary>Disables a biller (or a specific service when serviceId is provided).</summary>
    /// <param name="id">The biller identifier.</param>
    /// <param name="request">Optional disable reason or specific service identifier.</param>
    /// <param name="cancellationToken">Token used to cancel the request.</param>
    /// <response code="200">Returns the updated biller after disabling.</response>
    /// <response code="400">The disable request is invalid.</response>
    /// <response code="403">The authenticated user is not an administrator.</response>
    /// <response code="404">The biller or service does not exist.</response>
    [HttpPatch("{id:guid}/disable")]
    [ProducesResponseType<BillerDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DisableBiller(
        Guid id,
        [FromBody] DisableBillerRequestDto? request,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst("admin_id")?.Value, out var adminId))
            return Forbid();

        var result = await _catalogService.DisableBillerAsync(adminId, id, request, cancellationToken);
        if (result.IsSuccess)
            return Ok(result.Data);

        return MapAdminFailure(result.ErrorCode, result.ErrorMessage);
    }

    private IActionResult MapAdminFailure(string? errorCode, string? errorMessage)
    {
        var error = new { errorCode, errorMessage };
        return errorCode switch
        {
            "INVALID_INPUT" => BadRequest(error),
            "ADMIN_NOT_FOUND" => Forbid(),
            "BILLER_NOT_FOUND" or "SERVICE_NOT_FOUND" => NotFound(error),
            "BILLER_CODE_EXISTS" => Conflict(error),
            _ => BadRequest(error)
        };
    }
}
