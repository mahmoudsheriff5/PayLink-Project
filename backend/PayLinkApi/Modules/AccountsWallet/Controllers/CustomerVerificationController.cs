using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;

namespace PayLinkApi.Modules.AccountsWallet.Controllers;

// Handles authenticated customers' automatic verification upgrade requests.
[ApiController]
[Route("api/customers")]
[Authorize(Roles = "CUSTOMER")]
public class CustomerVerificationController : ControllerBase
{
    private readonly ICustomerVerificationService _verificationService;

    public CustomerVerificationController(
        ICustomerVerificationService verificationService)
    {
        _verificationService = verificationService;
    }

    [HttpPatch("{customerId:guid}/verify")]
    public async Task<IActionResult> Upgrade(Guid customerId)
    {
        // A customer may only upgrade their own account.
        var customerClaim = User.FindFirst("customer_id")?.Value;

        if (!Guid.TryParse(customerClaim, out var authenticatedCustomerId) ||
            authenticatedCustomerId != customerId)
        {
            return Forbid();
        }

        var result = await _verificationService.UpgradeAsync(customerId);

        if (result.IsSuccess)
        {
            return Ok(new
            {
                customerId,
                verificationLevel = "VERIFIED",
                dailyPaymentLimitEgp = result.Data
            });
        }

        var error = new
        {
            errorCode = result.ErrorCode,
            message = result.ErrorMessage
        };

        return result.ErrorCode switch
        {
            "ALREADY_VERIFIED" => Conflict(error),

            "CUSTOMER_NOT_FOUND" or "USER_NOT_FOUND"
                => NotFound(error),

            "INSUFFICIENT_ACCOUNT_AGE"
                or "INSUFFICIENT_COMPLETED_PAYMENTS"
                or "INVALID_CUSTOMER_ID"
                or "INVALID_VERIFICATION_LEVEL"
                => BadRequest(error),

            _ => StatusCode(500, error)
        };
    }
}