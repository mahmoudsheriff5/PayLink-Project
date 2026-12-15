using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PayLink.Shared.DTOs;
using PayLinkApi.Modules.PaymentProcessing.DTOs;
using PayLinkApi.Modules.PaymentProcessing.Services;

namespace PayLinkApi.Modules.PaymentProcessing.Controllers;

[ApiController]
[Route("api/payments/{referenceCode}/refund-requests")]
[Authorize(Roles = "CUSTOMER")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public sealed class CustomerRefundRequestsController : ControllerBase
{
    private readonly IRefundRequestService _refundService;

    public CustomerRefundRequestsController(IRefundRequestService refundService)
    {
        _refundService = refundService;
    }

    /// <summary>Returns a customer's refund request.</summary>
    /// <param name="referenceCode">The PayLink payment reference.</param>
    /// <param name="refundRequestId">The refund request identifier.</param>
    /// <param name="cancellationToken">Token used to cancel the lookup.</param>
    /// <response code="200">Returns the refund request and its current status.</response>
    /// <response code="403">The refund request belongs to a different customer.</response>
    /// <response code="404">The payment or refund request does not exist.</response>
    [HttpGet("{refundRequestId:guid}")]
    [ProducesResponseType<RefundRequestResponseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(
        string referenceCode,
        Guid refundRequestId,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst("customer_id")?.Value, out var customerId))
            return Forbid();

        var result = await _refundService.GetAsync(
            referenceCode,
            refundRequestId,
            customerId,
            cancellationToken);
        if (result.IsSuccess)
            return Ok(result.Data);

        return result.ErrorCode switch
        {
            "FORBIDDEN" => Forbid(),
            "INVALID_INPUT" => BadRequest(new { result.ErrorCode, result.ErrorMessage }),
            _ => NotFound(new { result.ErrorCode, result.ErrorMessage })
        };
    }

    /// <summary>Creates a refund request for a completed payment owned by the customer.</summary>
    /// <param name="referenceCode">The completed PayLink payment reference.</param>
    /// <param name="request">The customer's reason for requesting a refund.</param>
    /// <param name="cancellationToken">Token used to cancel the request.</param>
    /// <response code="201">Creates and returns the refund request.</response>
    /// <response code="400">The supplied refund reason is invalid.</response>
    /// <response code="403">The payment belongs to a different customer.</response>
    /// <response code="404">The payment does not exist.</response>
    /// <response code="409">The payment is not eligible or already has a refund request.</response>
    [HttpPost]
    [ProducesResponseType<RefundRequestResponseDto>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        string referenceCode,
        [FromBody] CreateRefundRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst("customer_id")?.Value, out var customerId))
            return Forbid();

        var result = await _refundService.CreateAsync(
            referenceCode,
            customerId,
            request.Reason,
            cancellationToken);
        if (result.IsSuccess)
        {
            var value = result.Data!;
            return Created(
                $"/api/payments/{value.PaymentReferenceCode}/refund-requests/{value.RefundRequestId}",
                value);
        }

        return result.ErrorCode switch
        {
            "INVALID_INPUT" => BadRequest(new { result.ErrorCode, result.ErrorMessage }),
            "PAYMENT_NOT_FOUND" => NotFound(new { result.ErrorCode, result.ErrorMessage }),
            "FORBIDDEN" => Forbid(),
            _ => Conflict(new { result.ErrorCode, result.ErrorMessage })
        };
    }
}
