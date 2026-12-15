using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PayLinkApi.Modules.PaymentProcessing.DTOs;
using PayLinkApi.Modules.PaymentProcessing.Services;

namespace PayLinkApi.Modules.PaymentProcessing.Controllers;

[ApiController]
[Route("api/admin/stats")]
[Authorize(Roles = "ADMIN")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public sealed class AdminPaymentStatsController : ControllerBase
{
    private readonly IPaymentQueryService _paymentQuery;

    public AdminPaymentStatsController(IPaymentQueryService paymentQuery)
    {
        _paymentQuery = paymentQuery;
    }

    /// <summary>Returns daily payment totals grouped by biller for a UTC calendar day.</summary>
    /// <param name="date">UTC calendar date for which to aggregate payment totals.</param>
    /// <param name="cancellationToken">Token used to cancel the query.</param>
    /// <response code="200">Returns daily payment, fee, commission, and failure totals by biller.</response>
    /// <response code="400">The requested date is invalid.</response>
    /// <response code="403">The authenticated user is not an administrator.</response>
    /// <response code="503">Biller catalog data required for grouping is unavailable.</response>
    [HttpGet("daily")]
    [ProducesResponseType<DailyPaymentStatsResponseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetDaily(
        [FromQuery] DateOnly date,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst("admin_id")?.Value, out _))
            return Forbid();

        var result = await _paymentQuery.GetDailyStatsAsync(date, cancellationToken);
        if (result.IsSuccess)
            return Ok(result.Data);

        return result.ErrorCode switch
        {
            "BILLER_CATALOG_INCOMPLETE" => StatusCode(
                StatusCodes.Status503ServiceUnavailable,
                new { result.ErrorCode, result.ErrorMessage }),
            _ => BadRequest(new { result.ErrorCode, result.ErrorMessage })
        };
    }
}
