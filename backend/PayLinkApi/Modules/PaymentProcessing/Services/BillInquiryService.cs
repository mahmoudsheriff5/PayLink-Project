using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.PaymentProcessing.DTOs;

namespace PayLinkApi.Modules.PaymentProcessing.Services;

public sealed class BillInquiryService : IBillInquiryService
{
    private readonly IBillerCatalog _catalog;
    private readonly IBillerAdapterFactory _adapterFactory;
    private readonly IFeeCalculatorService _feeCalculator;
    private readonly ILogger<BillInquiryService> _logger;

    public BillInquiryService(
        IBillerCatalog catalog,
        IBillerAdapterFactory adapterFactory,
        IFeeCalculatorService feeCalculator,
        ILogger<BillInquiryService> logger)
    {
        _catalog = catalog;
        _adapterFactory = adapterFactory;
        _feeCalculator = feeCalculator;
        _logger = logger;
    }

    public async Task<WalletResult<BillInquiryResponseDto>> InquireAsync(
        Guid serviceId,
        IReadOnlyDictionary<Guid, string> inputValues,
        CancellationToken cancellationToken = default)
    {
        if (serviceId == Guid.Empty || inputValues == null)
            return Failure("INVALID_INPUT", "A valid service and input values are required.");

        var service = await _catalog.GetServiceAsync(serviceId, cancellationToken);
        if (service == null)
            return Failure("SERVICE_NOT_FOUND", "The selected service does not exist.");

        if (!service.IsActive)
            return Failure("SERVICE_INACTIVE", "The selected service is not active.");

        BillerInquiryResult inquiry;
        try
        {
            var adapter = _adapterFactory.GetAdapter(service.BillerCode);
            inquiry = await adapter.InquireAsync(
                new BillerInquiryRequest(service.ServiceId, inputValues),
                cancellationToken);
        }
        catch (KeyNotFoundException ex)
        {
            _logger.LogError(ex, "No biller adapter is configured for {BillerCode}.", service.BillerCode);
            return Failure("BILLER_ADAPTER_NOT_CONFIGURED", "The biller integration is unavailable.");
        }

        if (inquiry.Outcome == BillerInquiryOutcome.NoOutstandingBill)
            return Failure("NO_OUTSTANDING_BILL", "The biller reports no outstanding amount.");

        if (inquiry.Outcome != BillerInquiryOutcome.BillDue ||
            !inquiry.BillAmount.HasValue ||
            inquiry.BillAmount.Value <= 0m)
        {
            return Failure(
                inquiry.ErrorCode ?? "BILLER_INQUIRY_FAILED",
                inquiry.ErrorMessage ?? "The biller could not verify this bill.");
        }

        decimal billAmount = Math.Round(
            inquiry.BillAmount.Value,
            2,
            MidpointRounding.AwayFromZero);

        try
        {
            var fees = await _feeCalculator.CalculateAsync(
                service.ServiceId,
                billAmount,
                DateTime.UtcNow,
                service.BillerId,
                cancellationToken);

            var response = new BillInquiryResponseDto(
                billAmount,
                fees.Fee,
                fees.Total,
                fees.PromoApplied,
                inquiry.BillerReference);

            return Success(response);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogError(ex, "Fee calculation failed for service {ServiceId}.", serviceId);
            return Failure("FEE_CONFIGURATION_INVALID", "The service fee could not be verified.");
        }
    }

    private static WalletResult<BillInquiryResponseDto> Success(BillInquiryResponseDto data)
        => new(true, data, null, null);

    private static WalletResult<BillInquiryResponseDto> Failure(string code, string message)
        => new(false, null, code, message);
}
