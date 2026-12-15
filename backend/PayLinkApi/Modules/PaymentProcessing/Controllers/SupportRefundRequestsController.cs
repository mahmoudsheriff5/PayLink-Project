using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PayLink.Shared.DTOs;
using PayLinkApi.Modules.PaymentProcessing.DTOs;
using PayLinkApi.Modules.PaymentProcessing.Services;

namespace PayLinkApi.Modules.PaymentProcessing.Controllers;

[ApiController]
[Route("api/support/refund-requests")]
[Authorize(Roles = "SUPPORT")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public sealed class SupportRefundRequestsController : ControllerBase
{
    private readonly IRefundRequestService _refundService;

    public SupportRefundRequestsController(IRefundRequestService refundService)
    {
        _refundService = refundService;
    }

    /// <summary>Approves or rejects a pending refund request.</summary>
    /// <param name="id">The refund request identifier.</param>
    /// <param name="request">The support decision and optional review reason.</param>
    /// <param name="cancellationToken">Token used to cancel the review.</param>
    /// <response code="200">Returns the updated refund request.</response>
    /// <response code="400">The refund request or support decision is invalid.</response>
    /// <response code="403">The authenticated user is not support staff.</response>
    /// <response code="404">The refund request does not exist.</response>
    /// <response code="409">The refund request is no longer reviewable or refund credit failed.</response>
    [HttpPatch("{id:guid}")]
    [ProducesResponseType<RefundRequestResponseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Review(
        Guid id,
        [FromBody] ReviewRefundRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst("support_employee_id")?.Value, out var supportEmployeeId))
            return Forbid();

        var result = await _refundService.ReviewAsync(
            id,
            supportEmployeeId,
            request.Approve,
            request.Reason,
            cancellationToken);
        if (result.IsSuccess)
            return Ok(result.Data);

        return result.ErrorCode switch
        {
            "INVALID_INPUT" => BadRequest(new { result.ErrorCode, result.ErrorMessage }),
            "SUPPORT_EMPLOYEE_NOT_FOUND" => Forbid(),
            "REFUND_REQUEST_NOT_FOUND" => NotFound(new { result.ErrorCode, result.ErrorMessage }),
            _ => Conflict(new { result.ErrorCode, result.ErrorMessage })
        };
    }
}
