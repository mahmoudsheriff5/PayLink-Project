using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace PayLinkApi.Modules.BillerIntegration.Callbacks;

[ApiController]
[Route("api/callbacks/topupnet")]
public sealed class TopUpNetCallbackController : ControllerBase
{
    private readonly ITopUpNetCallbackService _callbackService;

    public TopUpNetCallbackController(ITopUpNetCallbackService callbackService)
    {
        _callbackService = callbackService;
    }

    /// <summary>Receives signed asynchronous payment result callbacks from TopUpNet.</summary>
    /// <param name="cancellationToken">Token used to cancel request processing.</param>
    /// <response code="200">The callback was processed or safely ignored as a duplicate.</response>
    /// <response code="400">The callback payload is invalid.</response>
    /// <response code="401">The X-TopUpNet-Signature header is missing or invalid.</response>
    /// <response code="404">The referenced payment does not exist.</response>
    /// <response code="409">The payment is not in a callback-eligible state.</response>
    [HttpPost]
    [AllowAnonymous]
    [ProducesResponseType<TopUpNetCallbackOutcome>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ReceiveCallback(CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        string rawBody = await reader.ReadToEndAsync(cancellationToken);
        string? signature = Request.Headers["X-TopUpNet-Signature"].FirstOrDefault();

        var outcome = await _callbackService.ProcessAsync(rawBody, signature, cancellationToken);
        return StatusCode(outcome.StatusCode, outcome);
    }
}
