using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PayLink.Shared.DTOs;
using PayLinkApi.Modules.FeesCommissions.DTOs;
using PayLinkApi.Modules.FeesCommissions.Services;

namespace PayLinkApi.Modules.FeesCommissions.Controllers;

[ApiController]
[Route("api/admin")]
[Authorize(Roles = "ADMIN")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public sealed class AdminFeeConfigurationController : ControllerBase
{
    private readonly IFeeConfigurationService _configurationService;

    public AdminFeeConfigurationController(IFeeConfigurationService configurationService)
    {
        _configurationService = configurationService;
    }

    /// <summary>Returns a promotion by ID.</summary>
    /// <param name="promotionId">The promotion identifier.</param>
    /// <param name="cancellationToken">Token used to cancel the lookup.</param>
    /// <response code="200">Returns the configured promotion.</response>
    /// <response code="403">The authenticated user is not an administrator.</response>
    /// <response code="404">The promotion does not exist.</response>
    [HttpGet("promotions/{promotionId:guid}")]
    [ProducesResponseType<PromotionResponseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPromotion(
        Guid promotionId,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst("admin_id")?.Value, out var adminId))
            return Forbid();

        var result = await _configurationService.GetPromotionAsync(
            adminId,
            promotionId,
            cancellationToken);
        if (result.IsSuccess)
            return Ok(result.Data);

        return result.ErrorCode switch
        {
            "INVALID_INPUT" => BadRequest(new { result.ErrorCode, result.ErrorMessage }),
            "ADMIN_NOT_FOUND" => Forbid(),
            _ => NotFound(new { result.ErrorCode, result.ErrorMessage })
        };
    }

    /// <summary>Creates a new active fee rule for a service.</summary>
    /// <param name="serviceId">The service whose active fee rule should be updated.</param>
    /// <param name="request">The fee strategy and its decimal configuration values.</param>
    /// <param name="cancellationToken">Token used to cancel the update.</param>
    /// <response code="200">Returns the updated fee rule.</response>
    /// <response code="400">The fee strategy configuration is invalid.</response>
    /// <response code="403">The authenticated user is not an administrator.</response>
    /// <response code="404">The service does not exist.</response>
    /// <response code="409">The service is inactive.</response>
    /// <response code="500">The fee rule could not be saved.</response>
    [HttpPut("fee-rules/{serviceId:guid}")]
    [ProducesResponseType<FeeRuleResponseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> UpdateFeeRule(
        Guid serviceId,
        [FromBody] UpdateFeeRuleRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst("admin_id")?.Value, out var adminId))
            return Forbid();

        var result = await _configurationService.UpdateFeeRuleAsync(
            adminId,
            serviceId,
            request,
            cancellationToken);
        if (result.IsSuccess)
            return Ok(result.Data);

        return result.ErrorCode switch
        {
            "INVALID_INPUT" or "INVALID_FEE_RULE" => BadRequest(new { result.ErrorCode, result.ErrorMessage }),
            "ADMIN_NOT_FOUND" => Forbid(),
            "SERVICE_NOT_FOUND" => NotFound(new { result.ErrorCode, result.ErrorMessage }),
            "SERVICE_INACTIVE" => Conflict(new { result.ErrorCode, result.ErrorMessage }),
            _ => StatusCode(StatusCodes.Status500InternalServerError, new { result.ErrorCode, result.ErrorMessage })
        };
    }

    /// <summary>Creates a fee-waiver promotion for a biller.</summary>
    /// <param name="request">Biller, promotion name, active dates, and active state.</param>
    /// <param name="cancellationToken">Token used to cancel the creation.</param>
    /// <response code="201">Creates and returns the fee-waiver promotion.</response>
    /// <response code="400">The promotion details or date range are invalid.</response>
    /// <response code="403">The authenticated user is not an administrator.</response>
    /// <response code="404">The biller does not exist.</response>
    /// <response code="409">The biller is inactive.</response>
    /// <response code="500">The promotion could not be saved.</response>
    [HttpPost("promotions")]
    [ProducesResponseType<PromotionResponseDto>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> CreatePromotion(
        [FromBody] CreatePromotionRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst("admin_id")?.Value, out var adminId))
            return Forbid();

        var result = await _configurationService.CreatePromotionAsync(
            adminId,
            request,
            cancellationToken);
        if (result.IsSuccess)
        {
            var promotion = result.Data!;
            return Created($"/api/admin/promotions/{promotion.Id}", promotion);
        }

        return result.ErrorCode switch
        {
            "INVALID_INPUT" => BadRequest(new { result.ErrorCode, result.ErrorMessage }),
            "ADMIN_NOT_FOUND" => Forbid(),
            "BILLER_NOT_FOUND" => NotFound(new { result.ErrorCode, result.ErrorMessage }),
            "BILLER_INACTIVE" => Conflict(new { result.ErrorCode, result.ErrorMessage }),
            _ => StatusCode(StatusCodes.Status500InternalServerError, new { result.ErrorCode, result.ErrorMessage })
        };
    }
}
