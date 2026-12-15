using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PayLink.Shared.DTOs;
using PayLinkApi.Modules.PaymentProcessing.DTOs;
using PayLinkApi.Modules.PaymentProcessing.Services;

namespace PayLinkApi.Modules.PaymentProcessing.Controllers;

[ApiController]
[Route("api/payments")]
[Authorize]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public sealed class PaymentsController : ControllerBase
{
    private readonly IPaymentOrchestrationService _paymentService;
    private readonly IPaymentQueryService _paymentQuery;

    public PaymentsController(
        IPaymentOrchestrationService paymentService,
        IPaymentQueryService paymentQuery)
    {
        _paymentService = paymentService;
        _paymentQuery = paymentQuery;
    }

    /// <summary>Creates and processes a wallet payment using the supplied idempotency key.</summary>
    /// <param name="idempotencyKey">Unique request key used to prevent duplicate charges.</param>
    /// <param name="request">Service, customer (for agent payments), and biller input values.</param>
    /// <param name="cancellationToken">Token used to cancel the request.</param>
    /// <response code="200">The payment completed or was refunded after biller refusal.</response>
    /// <response code="202">The biller accepted the request asynchronously or its result is unknown.</response>
    /// <response code="400">The request or idempotency key is invalid.</response>
    /// <response code="403">The authenticated user cannot initiate this payment.</response>
    /// <response code="409">The idempotency key was reused with a different payload.</response>
    /// <response code="422">The payment was rejected or the wallet could not fund it.</response>
    /// <response code="500">An internal payment-processing error occurred.</response>
    [HttpPost]
    [Authorize(Roles = "CUSTOMER,AGENT")]
    [ProducesResponseType<PaymentResponseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<PaymentResponseDto>(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Pay(
        [Required, FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        [FromBody] PayBillRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var actorId))
            return Forbid();

        var role = User.FindFirst("role")?.Value?.ToUpperInvariant();
        Guid customerId;
        Guid? agentId = null;
        if (role == "CUSTOMER" &&
            Guid.TryParse(User.FindFirst("customer_id")?.Value, out var authenticatedCustomerId))
        {
            customerId = authenticatedCustomerId;
        }
        else if (role == "AGENT" &&
                 Guid.TryParse(User.FindFirst("agent_id")?.Value, out var authenticatedAgentId) &&
                 request.CustomerId.HasValue)
        {
            customerId = request.CustomerId.Value;
            agentId = authenticatedAgentId;
        }
        else
        {
            return Forbid();
        }

        if (string.IsNullOrWhiteSpace(idempotencyKey))
            return BadRequest(new { errorCode = "IDEMPOTENCY_KEY_REQUIRED", message = "Idempotency-Key header is required." });

        var result = await _paymentService.PayAsync(
            actorId,
            role!,
            customerId,
            agentId,
            request.ServiceId,
            request.InputValues,
            idempotencyKey,
            cancellationToken);

        if (!result.IsSuccess)
            return MapFailure(result);

        var payment = result.Data!;
        if (payment.Status is "SENT_TO_BILLER" or "UNKNOWN")
            return Accepted(payment);
        if (payment.Status == "REJECTED")
            return UnprocessableEntity(payment);

        return Ok(payment);
    }

    /// <summary>Returns a payment and its full status history to its owner or support.</summary>
    /// <param name="referenceCode">The PayLink payment reference.</param>
    /// <param name="cancellationToken">Token used to cancel the lookup.</param>
    /// <response code="200">Returns payment details and chronological status history.</response>
    /// <response code="403">The requester is not allowed to view this payment.</response>
    /// <response code="404">No payment matches the reference.</response>
    [HttpGet("{referenceCode}")]
    [Authorize(Roles = "CUSTOMER,AGENT,SUPPORT")]
    [ProducesResponseType<PaymentDetailsResponseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetByReference(
        string referenceCode,
        CancellationToken cancellationToken)
    {
        var role = User.FindFirst("role")?.Value?.ToUpperInvariant();
        string claimName = role switch
        {
            "CUSTOMER" => "customer_id",
            "AGENT" => "agent_id",
            "SUPPORT" => "support_employee_id",
            _ => string.Empty
        };

        if (!Guid.TryParse(User.FindFirst(claimName)?.Value, out var requesterId))
            return Forbid();

        var result = await _paymentQuery.GetByReferenceAsync(
            referenceCode,
            requesterId,
            role!,
            cancellationToken);

        if (result.IsSuccess)
            return Ok(result.Data);

        return result.ErrorCode switch
        {
            "PAYMENT_NOT_FOUND" => NotFound(new { result.ErrorCode, result.ErrorMessage }),
            "FORBIDDEN" => Forbid(),
            _ => BadRequest(new { result.ErrorCode, result.ErrorMessage })
        };
    }

    private IActionResult MapFailure(WalletResult<PaymentResponseDto> result)
    {
        var error = new { result.ErrorCode, result.ErrorMessage };
        return result.ErrorCode switch
        {
            "INVALID_INPUT" => BadRequest(error),
            "FORBIDDEN" => Forbid(),
            "IDEMPOTENCY_CONFLICT" => Conflict(error),
            "CUSTOMER_NOT_FOUND" or "AGENT_NOT_FOUND" or "CUSTOMER_WALLET_NOT_FOUND" => UnprocessableEntity(error),
            _ => StatusCode(StatusCodes.Status500InternalServerError, error)
        };
    }
}
