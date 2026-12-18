using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using PayLink.Shared.DTOs;
using PayLink.Shared.Messaging;
using PayLinkApi.Infrastructure.Messaging;
using PayLinkApi.Modules.Reconciliation.DTOs;
using PayLinkApi.Modules.Reconciliation.Services;

namespace PayLinkApi.Modules.Reconciliation.Controllers;

[ApiController]
[Route("api/reconciliation")]
[Authorize(Roles = "ADMIN,SUPPORT")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public sealed class ReconciliationController : ControllerBase
{
    private readonly IReconciliationService _reconciliationService;
    private readonly ISettlementBatchEventPublisher _batchEventPublisher;
    private readonly IOptions<RabbitMqOptions> _rabbitMqOptions;

    public ReconciliationController(
        IReconciliationService reconciliationService,
        ISettlementBatchEventPublisher batchEventPublisher,
        IOptions<RabbitMqOptions> rabbitMqOptions)
    {
        _reconciliationService = reconciliationService;
        _batchEventPublisher = batchEventPublisher;
        _rabbitMqOptions = rabbitMqOptions;
    }

    /// <summary>Ingests a biller settlement file (CSV or JSON records) and generates a reconciliation report.</summary>
    [HttpPost("batches")]
    [ProducesResponseType<ReconciliationReportDto>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CreateBatch(
        [FromBody] CreateSettlementBatchRequestDto request,
        CancellationToken cancellationToken)
    {
        Guid? actorId = Guid.TryParse(User.FindFirst("sub")?.Value, out var parsed)
            ? parsed
            : null;

        var result = await _reconciliationService.ProcessSettlementBatchAsync(
            request,
            actorId,
            cancellationToken);

        if (!result.IsSuccess)
        {
            if (result.ErrorCode == "BILLER_NOT_FOUND")
            {
                return NotFound(new { errorCode = result.ErrorCode, message = result.ErrorMessage });
            }

            return BadRequest(new { errorCode = result.ErrorCode, message = result.ErrorMessage });
        }

        return CreatedAtAction(
            nameof(GetBatchReport),
            new { id = result.Data!.BatchId },
            result.Data);
    }

    /// <summary>Queues a biller settlement file for asynchronous reconciliation by PayLink.Reconciliation.Worker via RabbitMQ.</summary>
    [HttpPost("batches/async")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> EnqueueBatch(
        [FromBody] CreateSettlementBatchRequestDto request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.FileName) ||
            (string.IsNullOrWhiteSpace(request.CsvContent) && (request.Records is null || request.Records.Count == 0)))
        {
            return BadRequest(new { errorCode = "INVALID_SETTLEMENT_FILE", message = "FileName and csvContent or records are required." });
        }

        Guid? actorId = Guid.TryParse(User.FindFirst("sub")?.Value, out var parsed)
            ? parsed
            : null;

        if (!_rabbitMqOptions.Value.UseRabbitMq)
        {
            var syncResult = await _reconciliationService.ProcessSettlementBatchAsync(request, actorId, cancellationToken);
            if (!syncResult.IsSuccess)
            {
                return BadRequest(new { errorCode = syncResult.ErrorCode, message = syncResult.ErrorMessage });
            }

            return Accepted(syncResult.Data);
        }

        var csvContent = request.CsvContent;
        if (string.IsNullOrWhiteSpace(csvContent) && request.Records is not null)
        {
            csvContent = "biller_reference,settled_amount\n" +
                string.Join('\n', request.Records.Select(r => $"{r.BillerReference},{r.SettledAmount}"));
        }

        var evt = new SettlementBatchUploadedEvent(
            request.BillerId,
            request.BillerCode,
            request.SettlementDate,
            request.FileName,
            csvContent,
            actorId,
            DateTimeOffset.UtcNow);

        await _batchEventPublisher.PublishSettlementUploadedAsync(evt, cancellationToken);

        return Accepted(new
        {
            status = "QUEUED",
            fileName = request.FileName,
            settlementDate = request.SettlementDate,
            message = "Settlement batch queued on RabbitMQ for PayLink.Reconciliation.Worker."
        });
    }

    /// <summary>Returns the reconciliation summary and flagged discrepancies for a settlement batch.</summary>
    [HttpGet("batches/{id:guid}/report")]
    [ProducesResponseType<ReconciliationReportDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetBatchReport(
        Guid id,
        CancellationToken cancellationToken)
    {
        var result = await _reconciliationService.GetBatchReportAsync(id, cancellationToken);
        if (!result.IsSuccess)
        {
            return NotFound(new { errorCode = result.ErrorCode, message = result.ErrorMessage });
        }

        return Ok(result.Data);
    }
}
