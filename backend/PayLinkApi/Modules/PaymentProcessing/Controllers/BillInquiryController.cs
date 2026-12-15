using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PayLink.Shared.DTOs;
using PayLinkApi.Modules.PaymentProcessing.DTOs;
using PayLinkApi.Modules.PaymentProcessing.Services;

namespace PayLinkApi.Modules.PaymentProcessing.Controllers;

[ApiController]
[Route("api/payments/inquiry")]
[Authorize(Roles = "CUSTOMER,AGENT")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public sealed class BillInquiryController : ControllerBase
{
    private readonly IBillInquiryService _billInquiry;

    public BillInquiryController(IBillInquiryService billInquiry)
    {
        _billInquiry = billInquiry;
    }

    /// <summary>Inquires a bill and returns the verified amount with PayLink fees.</summary>
    /// <param name="request">Service and biller-specific input values to inquire.</param>
    /// <param name="cancellationToken">Token used to cancel the inquiry.</param>
    /// <response code="200">Returns the bill and calculated fee preview.</response>
    /// <response code="400">The inquiry request is invalid.</response>
    /// <response code="404">The requested service does not exist.</response>
    /// <response code="409">The requested service is inactive.</response>
    /// <response code="422">The biller reports no outstanding bill.</response>
    /// <response code="502">The biller could not verify the bill.</response>
    /// <response code="503">The biller integration or fee configuration is unavailable.</response>
    [HttpPost]
    [ProducesResponseType<BillInquiryResponseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> Inquire(
        [FromBody] BillInquiryRequestDto request,
        CancellationToken cancellationToken)
    {
        var result = await _billInquiry.InquireAsync(
            request.ServiceId,
            request.InputValues,
            cancellationToken);

        if (result.IsSuccess)
            return Ok(result.Data);

        return result.ErrorCode switch
        {
            "INVALID_INPUT" => BadRequest(new { result.ErrorCode, result.ErrorMessage }),
            "SERVICE_NOT_FOUND" => NotFound(new { result.ErrorCode, result.ErrorMessage }),
            "SERVICE_INACTIVE" => Conflict(new { result.ErrorCode, result.ErrorMessage }),
            "NO_OUTSTANDING_BILL" => UnprocessableEntity(new { result.ErrorCode, result.ErrorMessage }),
            "BILLER_ADAPTER_NOT_CONFIGURED" => StatusCode(StatusCodes.Status503ServiceUnavailable, new { result.ErrorCode, result.ErrorMessage }),
            "FEE_CONFIGURATION_INVALID" => StatusCode(StatusCodes.Status503ServiceUnavailable, new { result.ErrorCode, result.ErrorMessage }),
            _ => StatusCode(StatusCodes.Status502BadGateway, new { result.ErrorCode, result.ErrorMessage })
        };
    }
}
