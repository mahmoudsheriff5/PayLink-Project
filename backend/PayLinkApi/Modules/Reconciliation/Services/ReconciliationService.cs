using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PayLink.Shared.Interfaces;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.Reconciliation.DTOs;
using PayLinkApi.Modules.Reconciliation.Entities;

namespace PayLinkApi.Modules.Reconciliation.Services;

public interface IReconciliationService
{
    Task<ReconciliationResult<ReconciliationReportDto>> ProcessSettlementBatchAsync(
        CreateSettlementBatchRequestDto request,
        Guid? actorUserId,
        CancellationToken cancellationToken = default);

    Task<ReconciliationResult<ReconciliationReportDto>> GetBatchReportAsync(
        Guid batchId,
        CancellationToken cancellationToken = default);
}

// Compares a biller's daily settlement file against PayLink payments and flags discrepancies without mutating payments.
public sealed class ReconciliationService : IReconciliationService
{
    private readonly PayLinkDbContext _db;
    private readonly IAuditLogService _auditLogService;

    public ReconciliationService(
        PayLinkDbContext db,
        IAuditLogService auditLogService)
    {
        _db = db;
        _auditLogService = auditLogService;
    }

    public async Task<ReconciliationResult<ReconciliationReportDto>> ProcessSettlementBatchAsync(
        CreateSettlementBatchRequestDto request,
        Guid? actorUserId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.FileName))
        {
            return ReconciliationResult<ReconciliationReportDto>.Fail(
                "INVALID_FILE_NAME",
                "Settlement file name is required.");
        }

        var biller = request.BillerId.HasValue
            ? await _db.Billers.FirstOrDefaultAsync(b => b.Id == request.BillerId.Value, cancellationToken)
            : !string.IsNullOrWhiteSpace(request.BillerCode)
                ? await _db.Billers.FirstOrDefaultAsync(b => b.Code == request.BillerCode.Trim().ToUpperInvariant(), cancellationToken)
                : null;

        if (biller is null)
        {
            return ReconciliationResult<ReconciliationReportDto>.Fail(
                "BILLER_NOT_FOUND",
                "Target biller was not found.");
        }

        var batch = new SettlementBatch
        {
            Id = Guid.NewGuid(),
            BillerId = biller.Id,
            SettlementDate = request.SettlementDate,
            FileName = request.FileName.Trim(),
            Status = "PROCESSING",
            ProcessedAt = DateTime.UtcNow
        };

        _db.SettlementBatches.Add(batch);

        if (!TryParseLineItems(request, out var lineItems, out var parseError))
        {
            batch.Status = "FAILED";
            batch.ErrorDetails = parseError;
            batch.ProcessedAt = DateTime.UtcNow;

            await _auditLogService.LogAsync(
                actorUserId,
                actorUserId.HasValue ? "USER" : "SYSTEM",
                "RECONCILIATION_BATCH_FAILED",
                "SettlementBatch",
                batch.Id,
                parseError!,
                JsonSerializer.Serialize(new { biller.Code, request.FileName, request.SettlementDate }));

            await _db.SaveChangesAsync(cancellationToken);

            return ReconciliationResult<ReconciliationReportDto>.Fail(
                "INVALID_SETTLEMENT_FILE",
                parseError!);
        }

        var billerServiceIds = await _db.BillerServices
            .AsNoTracking()
            .Where(s => s.BillerId == biller.Id)
            .Select(s => s.Id)
            .ToListAsync(cancellationToken);

        var dayStart = request.SettlementDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var dayEnd = dayStart.AddDays(1);

        var incomingRefs = lineItems
            .Select(i => i.BillerReference)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Load payments for this biller on the settlement date OR matching any incoming reference.
        var candidatePayments = await _db.Payments
            .AsNoTracking()
            .Where(p =>
                billerServiceIds.Contains(p.ServiceId) &&
                ((p.CreatedAt >= dayStart && p.CreatedAt < dayEnd)
                    || (p.BillerReference != null && incomingRefs.Contains(p.BillerReference))
                    || incomingRefs.Contains(p.ReferenceCode)))
            .ToListAsync(cancellationToken);

        var matchedPaymentIds = new HashSet<Guid>();
        var settlementRecords = new List<SettlementRecord>();

        foreach (var item in lineItems)
        {
            var payment = candidatePayments.FirstOrDefault(p =>
                string.Equals(p.BillerReference, item.BillerReference, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.ReferenceCode, item.BillerReference, StringComparison.OrdinalIgnoreCase));

            if (payment is null)
            {
                settlementRecords.Add(new SettlementRecord
                {
                    Id = Guid.NewGuid(),
                    BatchId = batch.Id,
                    PaymentId = null,
                    BillerReference = item.BillerReference,
                    SettledAmount = item.SettledAmount,
                    ReconciliationStatus = "MISSING_IN_PAYLINK",
                    DiscrepancyNotes = $"Biller settled reference '{item.BillerReference}' ({item.SettledAmount:0.00} EGP), which does not exist in PayLink."
                });
                continue;
            }

            matchedPaymentIds.Add(payment.Id);

            if (payment.Status == "COMPLETED")
            {
                if (payment.BillAmount == item.SettledAmount)
                {
                    settlementRecords.Add(new SettlementRecord
                    {
                        Id = Guid.NewGuid(),
                        BatchId = batch.Id,
                        PaymentId = payment.Id,
                        BillerReference = item.BillerReference,
                        SettledAmount = item.SettledAmount,
                        ReconciliationStatus = "MATCHED",
                        DiscrepancyNotes = null
                    });
                }
                else
                {
                    settlementRecords.Add(new SettlementRecord
                    {
                        Id = Guid.NewGuid(),
                        BatchId = batch.Id,
                        PaymentId = payment.Id,
                        BillerReference = item.BillerReference,
                        SettledAmount = item.SettledAmount,
                        ReconciliationStatus = "MISMATCH",
                        DiscrepancyNotes = $"Amount mismatch for payment {payment.ReferenceCode}: PayLink bill_amount={payment.BillAmount:0.00} EGP vs biller settled_amount={item.SettledAmount:0.00} EGP."
                    });
                }
            }
            else
            {
                // Hard Case #7: Never auto-mutate a Failed/Refunded/Rejected/Unknown payment during batch reconciliation.
                settlementRecords.Add(new SettlementRecord
                {
                    Id = Guid.NewGuid(),
                    BatchId = batch.Id,
                    PaymentId = payment.Id,
                    BillerReference = item.BillerReference,
                    SettledAmount = item.SettledAmount,
                    ReconciliationStatus = "MISMATCH",
                    DiscrepancyNotes = $"Status mismatch for payment {payment.ReferenceCode}: PayLink status is '{payment.Status}', but biller settled {item.SettledAmount:0.00} EGP. Flagged for support review without modifying payment status or wallet."
                });
            }
        }

        // Flag COMPLETED PayLink payments from that settlement day that were absent from the biller's file.
        var missingInBillerPayments = candidatePayments
            .Where(p =>
                p.Status == "COMPLETED" &&
                p.CreatedAt >= dayStart &&
                p.CreatedAt < dayEnd &&
                !matchedPaymentIds.Contains(p.Id));

        foreach (var payment in missingInBillerPayments)
        {
            settlementRecords.Add(new SettlementRecord
            {
                Id = Guid.NewGuid(),
                BatchId = batch.Id,
                PaymentId = payment.Id,
                BillerReference = payment.BillerReference ?? payment.ReferenceCode,
                SettledAmount = 0m,
                ReconciliationStatus = "MISSING_IN_BILLER",
                DiscrepancyNotes = $"PayLink has COMPLETED payment {payment.ReferenceCode} ({payment.BillAmount:0.00} EGP) missing from biller settlement file."
            });
        }

        _db.SettlementRecords.AddRange(settlementRecords);
        batch.Status = "COMPLETED";
        batch.ProcessedAt = DateTime.UtcNow;

        await _auditLogService.LogAsync(
            actorUserId,
            actorUserId.HasValue ? "USER" : "SYSTEM",
            "RECONCILIATION_BATCH_COMPLETED",
            "SettlementBatch",
            batch.Id,
            $"Processed {settlementRecords.Count} reconciliation records for {biller.Code}.",
            JsonSerializer.Serialize(new
            {
                biller.Code,
                batch.FileName,
                batch.SettlementDate,
                Total = settlementRecords.Count,
                Matched = settlementRecords.Count(r => r.ReconciliationStatus == "MATCHED"),
                Mismatch = settlementRecords.Count(r => r.ReconciliationStatus == "MISMATCH"),
                MissingInPayLink = settlementRecords.Count(r => r.ReconciliationStatus == "MISSING_IN_PAYLINK"),
                MissingInBiller = settlementRecords.Count(r => r.ReconciliationStatus == "MISSING_IN_BILLER")
            }));

        await _db.SaveChangesAsync(cancellationToken);

        return ReconciliationResult<ReconciliationReportDto>.Ok(BuildReport(batch, biller.Code, settlementRecords));
    }

    public async Task<ReconciliationResult<ReconciliationReportDto>> GetBatchReportAsync(
        Guid batchId,
        CancellationToken cancellationToken = default)
    {
        var batch = await _db.SettlementBatches
            .AsNoTracking()
            .Include(b => b.Biller)
            .Include(b => b.Records)
            .FirstOrDefaultAsync(b => b.Id == batchId, cancellationToken);

        if (batch is null)
        {
            return ReconciliationResult<ReconciliationReportDto>.Fail(
                "BATCH_NOT_FOUND",
                $"Settlement batch '{batchId}' was not found.");
        }

        return ReconciliationResult<ReconciliationReportDto>.Ok(
            BuildReport(batch, batch.Biller.Code, batch.Records.ToList()));
    }

    private static bool TryParseLineItems(
        CreateSettlementBatchRequestDto request,
        out List<SettlementLineItemDto> items,
        out string? error)
    {
        items = new List<SettlementLineItemDto>();
        error = null;

        if (request.Records is not null && request.Records.Count > 0)
        {
            foreach (var rec in request.Records)
            {
                if (string.IsNullOrWhiteSpace(rec.BillerReference))
                {
                    error = "Every settlement record must include a non-empty billerReference.";
                    return false;
                }

                if (rec.SettledAmount <= 0m)
                {
                    error = $"Invalid settled amount '{rec.SettledAmount}' for reference '{rec.BillerReference}'.";
                    return false;
                }

                items.Add(new SettlementLineItemDto(rec.BillerReference.Trim(), rec.SettledAmount));
            }

            return true;
        }

        if (string.IsNullOrWhiteSpace(request.CsvContent))
        {
            error = "Either csvContent or records must be provided.";
            return false;
        }

        var lines = request.CsvContent
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (lines.Length == 0)
        {
            error = "Settlement CSV content is empty.";
            return false;
        }

        var startIndex = lines[0].StartsWith("biller_reference", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        for (var i = startIndex; i < lines.Length; i++)
        {
            var parts = lines[i].Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[0]))
            {
                error = $"Invalid CSV line {i + 1}: expected 'biller_reference,settled_amount'.";
                return false;
            }

            if (!decimal.TryParse(parts[1], NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) || amount <= 0m)
            {
                error = $"Invalid settled amount on CSV line {i + 1}: '{parts[1]}'.";
                return false;
            }

            items.Add(new SettlementLineItemDto(parts[0], amount));
        }

        if (items.Count == 0)
        {
            error = "Settlement CSV contains no data rows.";
            return false;
        }

        return true;
    }

    private static ReconciliationReportDto BuildReport(
        SettlementBatch batch,
        string billerCode,
        IReadOnlyList<SettlementRecord> records)
    {
        var recordDtos = records
            .OrderBy(r => r.ReconciliationStatus)
            .ThenBy(r => r.BillerReference)
            .Select(r => new SettlementRecordDto(
                r.Id,
                r.PaymentId,
                r.BillerReference,
                r.SettledAmount,
                r.ReconciliationStatus,
                r.DiscrepancyNotes))
            .ToList();

        return new ReconciliationReportDto(
            batch.Id,
            batch.BillerId,
            billerCode,
            batch.SettlementDate,
            batch.FileName,
            batch.Status,
            batch.ErrorDetails,
            batch.ProcessedAt,
            recordDtos.Count,
            recordDtos.Count(r => r.ReconciliationStatus == "MATCHED"),
            recordDtos.Count(r => r.ReconciliationStatus == "MISMATCH"),
            recordDtos.Count(r => r.ReconciliationStatus == "MISSING_IN_PAYLINK"),
            recordDtos.Count(r => r.ReconciliationStatus == "MISSING_IN_BILLER"),
            recordDtos);
    }
}
