using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PayLinkApi.Modules.BillerCatalog.DTOs;
using PayLinkApi.Modules.BillerCatalog.Services;

namespace PayLinkApi.Modules.BillerCatalog.Controllers;

[ApiController]
[Route("api/billers")]
[Authorize(Roles = "CUSTOMER,AGENT,ADMIN,SUPPORT")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public sealed class BillersController : ControllerBase
{
    private readonly IBillerCatalogService _catalogService;

    public BillersController(IBillerCatalogService catalogService)
    {
        _catalogService = catalogService;
    }

    /// <summary>Returns all active billers that currently offer active payment services.</summary>
    /// <param name="cancellationToken">Token used to cancel the request.</param>
    /// <response code="200">Returns active billers or a message when no services are available.</response>
    [HttpGet]
    [ProducesResponseType<BillerListResponseDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetActiveBillers(CancellationToken cancellationToken)
    {
        var billers = await _catalogService.GetActiveBillersAsync(cancellationToken);
        string? message = billers.Count == 0
            ? "No payment services are currently available."
            : null;

        return Ok(new BillerListResponseDto(billers, message));
    }

    /// <summary>Returns active services and required dynamic input fields for a biller.</summary>
    /// <param name="id">The biller identifier.</param>
    /// <param name="cancellationToken">Token used to cancel the request.</param>
    /// <response code="200">Returns active services and ordered field definitions.</response>
    /// <response code="400">The biller identifier is invalid.</response>
    /// <response code="404">The biller does not exist.</response>
    /// <response code="409">The biller is inactive.</response>
    [HttpGet("{id:guid}/services")]
    [ProducesResponseType<IReadOnlyList<BillerServiceDetailDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> GetActiveServices(
        Guid id,
        CancellationToken cancellationToken)
    {
        var result = await _catalogService.GetActiveServicesByBillerAsync(id, cancellationToken);
        if (result.IsSuccess)
            return Ok(result.Data);

        var error = new { result.ErrorCode, result.ErrorMessage };
        return result.ErrorCode switch
        {
            "INVALID_INPUT" => BadRequest(error),
            "BILLER_NOT_FOUND" => NotFound(error),
            "BILLER_INACTIVE" => Conflict(error),
            _ => BadRequest(error)
        };
    }
}
