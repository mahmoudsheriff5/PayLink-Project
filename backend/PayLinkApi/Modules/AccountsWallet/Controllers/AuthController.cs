using Microsoft.AspNetCore.Mvc;
using PayLinkApi.Modules.AccountsWallet.DTOs;
using PayLinkApi.Modules.AccountsWallet.Services;

namespace PayLinkApi.Modules.AccountsWallet.Controllers;

// Exposes customer registration, customer login, and support login endpoints.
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

    // Authenticates an agent and returns an AGENT-role JWT.
    [HttpPost("agent/login")]
    public async Task<IActionResult> AgentLogin([FromBody] LoginRequest request)
    {
        var result = await _authService.AgentLoginAsync(request);

        if (result.IsSuccess)
            return Ok(result);

        return result.ErrorCode switch
        {
            "INVALID_CREDENTIALS" => Unauthorized(result),
            "ACCOUNT_BLOCKED" or "AGENT_PROFILE_NOT_FOUND" => StatusCode(StatusCodes.Status403Forbidden, result),
            _ => BadRequest(result)
        };
    }

    // Authenticates a support employee and returns a SUPPORT-role JWT.
    [HttpPost("support/login")]
    public async Task<IActionResult> SupportLogin(
        [FromBody] LoginRequest request)
    {
        var result = await _authService.SupportLoginAsync(request);

        if (result.IsSuccess)
            return Ok(result);

        return result.ErrorCode switch
        {
            "INVALID_CREDENTIALS" =>
                Unauthorized(result),

            "ACCOUNT_BLOCKED" or
            "SUPPORT_PROFILE_NOT_FOUND" =>
                StatusCode(StatusCodes.Status403Forbidden, result),

            _ => BadRequest(result)
        };
    }
    // Authenticates an administrator and returns an ADMIN-role JWT.
    [HttpPost("admin/login")]
    public async Task<IActionResult> AdminLogin(
        [FromBody] LoginRequest request)
    {
        var result = await _authService.AdminLoginAsync(request);

        if (result.IsSuccess)
            return Ok(result);

        return result.ErrorCode switch
        {
            "INVALID_CREDENTIALS" =>
                Unauthorized(result),

            "ACCOUNT_BLOCKED" or
            "ADMIN_PROFILE_NOT_FOUND" =>
                StatusCode(StatusCodes.Status403Forbidden, result),

            _ => BadRequest(result)
        };
    }
}