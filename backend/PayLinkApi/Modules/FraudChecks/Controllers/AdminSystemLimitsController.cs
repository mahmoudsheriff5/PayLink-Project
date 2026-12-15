using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PayLink.Shared.DTOs;
using PayLinkApi.Modules.FraudChecks.DTOs;
using PayLinkApi.Modules.FraudChecks.Services;

namespace PayLinkApi.Modules.FraudChecks.Controllers;

// Exposes system-limit management endpoints exclusively to administrators.
[ApiController]
[Route("api/admin/configs/limits")]
[Authorize(Roles = "ADMIN")]
public class AdminSystemLimitsController : ControllerBase
{
    private readonly IAdminSystemLimitsService _limitsService;

    public AdminSystemLimitsController(
        IAdminSystemLimitsService limitsService)
    {
        _limitsService = limitsService;
    }

    // GET: api/admin/configs/limits
    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        // Gets the administrator ID from the authenticated JWT.
        if (!Guid.TryParse(
            User.FindFirst("admin_id")?.Value,
            out var adminId))
        {
            return Forbid();
        }

        var result = await _limitsService.GetAllAsync(adminId);

        if (result.IsSuccess)
        {
            return Ok(result.Data);
        }

        return MapFailure(result);
    }

    // PUT: api/admin/configs/limits
    [HttpPut]
    public async Task<IActionResult> Update(
        [FromBody] UpdateSystemLimitsRequest request)
    {
        // Gets the administrator ID from the authenticated JWT.
        if (!Guid.TryParse(
            User.FindFirst("admin_id")?.Value,
            out var adminId))
        {
            return Forbid();
        }

        var result = await _limitsService.UpdateAsync(
            adminId,
            request);

        if (result.IsSuccess)
        {
            return Ok(result.Data);
        }

        return MapFailure(result);
    }

    // Converts expected service failures into appropriate HTTP responses.
    private IActionResult MapFailure<T>(WalletResult<T> result)
    {
        var error = new
        {
            errorCode = result.ErrorCode,
            message = result.ErrorMessage
        };

        return result.ErrorCode switch
        {
            "INVALID_INPUT"
                => BadRequest(error),

            "SYSTEM_LIMIT_CONFIG_NOT_FOUND"
                => NotFound(error),

            "ADMIN_NOT_FOUND" or "INVALID_ADMIN_ID"
                => StatusCode(403, error),

            _ => StatusCode(500, error)
        };
    }
}