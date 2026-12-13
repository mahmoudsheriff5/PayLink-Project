using Microsoft.AspNetCore.Mvc;
using PayLinkApi.Modules.AccountsWallet.DTOs;
using PayLinkApi.Modules.AccountsWallet.Services;

namespace PayLinkApi.Modules.AccountsWallet.Controllers;

// Exposes customer registration and login HTTP endpoints.
[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly IAuthService _authService;

    public AuthController(IAuthService authService)
    {
        _authService = authService;
    }

    [HttpPost("register")]
    public async Task<IActionResult> Register([FromBody] RegisterRequest request)
    {
        var result = await _authService.RegisterCustomerAsync(request);

        if (result.IsSuccess)
            return StatusCode(StatusCodes.Status201Created, result);

        if (result.ErrorCode is
            "EMAIL_ALREADY_EXISTS" or
            "PHONE_ALREADY_EXISTS" or
            "REGISTRATION_CONFLICT")
        {
            return Conflict(result);
        }

        return BadRequest(result);
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request)
    {
        var result = await _authService.LoginAsync(request);

        if (result.IsSuccess)
            return Ok(result);

        return result.ErrorCode switch
        {
            "INVALID_CREDENTIALS" =>
                Unauthorized(result),

            "ACCOUNT_BLOCKED" =>
                StatusCode(StatusCodes.Status403Forbidden, result),

            "CUSTOMER_PROFILE_NOT_FOUND" or
            "CUSTOMER_WALLET_NOT_FOUND" =>
                Conflict(result),

            _ => BadRequest(result)
        };
    }
}