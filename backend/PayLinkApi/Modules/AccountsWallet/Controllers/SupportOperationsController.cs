
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PayLinkApi.Modules.AccountsWallet.DTOs;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;

namespace PayLinkApi.Modules.AccountsWallet.Controllers;

// Exposes authenticated support operations for blocking and unblocking customers.
[ApiController]
[Route("api/support/customers")]
[Authorize(Roles = "SUPPORT")]
public class SupportOperationsController : ControllerBase
{
    private readonly ISupportOperationsService _supportService;

    public SupportOperationsController(ISupportOperationsService supportService)
    {
        _supportService = supportService;
    }

    // POST: api/support/customers/{customerId}/block
    [HttpPost("{customerId:guid}/block")]
    public async Task<IActionResult> BlockCustomer(
        Guid customerId,
        [FromBody] SupportBlockRequest request)
    {
        // Gets the acting support employee from the authenticated JWT.
        if (!Guid.TryParse(
            User.FindFirst("support_employee_id")?.Value,
            out var supportEmployeeId))
        {
            return Forbid();
        }

        var result = await _supportService.BlockCustomerAsync(
            customerId,
            supportEmployeeId,
            request.Reason);

        return MapResult(result, "BLOCKED");
    }

    // POST: api/support/customers/{customerId}/unblock
    [HttpPost("{customerId:guid}/unblock")]
    public async Task<IActionResult> UnblockCustomer(
        Guid customerId,
        [FromBody] SupportUnblockRequest request)
    {
        // Gets the acting support employee from the authenticated JWT.
        if (!Guid.TryParse(
            User.FindFirst("support_employee_id")?.Value,
            out var supportEmployeeId))
        {
            return Forbid();
        }

        var result = await _supportService.UnblockCustomerAsync(
            customerId,
            supportEmployeeId,
            request.Reason);

        return MapResult(result, "ACTIVE");
    }

    // Converts service results into appropriate HTTP responses.
    private IActionResult MapResult(
        WalletResult<Guid> result,
        string paymentAccess)
    {
        if (result.IsSuccess)
        {
            return Ok(new
            {
                customerId = result.Data,
                paymentAccess
            });
        }

        var error = new
        {
            result.ErrorCode,
            result.ErrorMessage
        };

        return result.ErrorCode switch
        {
            "ALREADY_BLOCKED" or "NOT_MANUALLY_BLOCKED"
                => Conflict(error),

            "CUSTOMER_NOT_FOUND"
                => NotFound(error),

            "SUPPORT_EMPLOYEE_NOT_FOUND"
                => StatusCode(403, error),

            "INVALID_INPUT"
                => BadRequest(error),

            _ => StatusCode(500, error)
        };
    }
}
