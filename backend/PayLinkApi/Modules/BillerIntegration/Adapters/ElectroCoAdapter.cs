using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using PayLink.Shared.DTOs;
using PayLinkApi.Modules.BillerCatalog.Services;
using PayLinkApi.Modules.BillerIntegration.Options;

namespace PayLinkApi.Modules.BillerIntegration.Adapters;

// Adapter for ElectroCo API v1 (REST JSON with EGP decimal amounts).
public sealed class ElectroCoAdapter : INamedBillerAdapter
{
    public const string Code = "ELECTROCO";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly BillerEndpointOptions _options;
    private readonly IBillerCatalogService? _catalogService;

    public ElectroCoAdapter(
        IHttpClientFactory httpClientFactory,
        IOptions<BillerIntegrationOptions> options,
        IBillerCatalogService? catalogService = null)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value.ElectroCo;
        _catalogService = catalogService;
    }

    public string BillerCode => Code;

    public async Task<BillerInquiryResult> InquireAsync(
        BillerInquiryRequest request,
        CancellationToken cancellationToken = default)
    {
        var meterNumber = await BillerInputHelper.ResolveFieldValueAsync(
            _catalogService,
            request.ServiceId,
            request.InputValues,
            "meter_number",
            cancellationToken);

        if (string.IsNullOrWhiteSpace(meterNumber))
        {
            return new BillerInquiryResult(
                BillerInquiryOutcome.Failed,
                null,
                null,
                "ELECTRO_INVALID_METER",
                "Meter number is required.");
        }

        try
        {
            var client = CreateClient();
            using var timeoutCts = CreateTimeoutCts(cancellationToken);
            using var response = await client.PostAsJsonAsync(
                "/api/v1/bills/inquire",
                new ElectroCoV1InquirePayload(meterNumber.Trim()),
                JsonOptions,
                timeoutCts.Token);

            if (!response.IsSuccessStatusCode)
            {
                return new BillerInquiryResult(
                    BillerInquiryOutcome.Failed,
                    null,
                    null,
                    $"ELECTRO_HTTP_{(int)response.StatusCode}",
                    "ElectroCo inquiry request failed.");
            }

            var body = await response.Content.ReadFromJsonAsync<ElectroCoV1InquireResponse>(
                JsonOptions,
                timeoutCts.Token);

            if (body == null)
            {
                return new BillerInquiryResult(
                    BillerInquiryOutcome.Failed,
                    null,
                    null,
                    "ELECTRO_EMPTY_RESPONSE",
                    "ElectroCo returned an empty inquiry response.");
            }

            if (!string.IsNullOrWhiteSpace(body.ErrorCode))
            {
                return new BillerInquiryResult(
                    BillerInquiryOutcome.Failed,
                    null,
                    null,
                    body.ErrorCode,
                    body.ErrorMessage ?? "ElectroCo inquiry failed.");
            }

            if (!body.HasOutstandingBill || body.Amount <= 0m)
            {
                return new BillerInquiryResult(
                    BillerInquiryOutcome.NoOutstandingBill,
                    0m,
                    body.BillReference,
                    null,
                    null);
            }

            return new BillerInquiryResult(
                BillerInquiryOutcome.BillDue,
                Math.Round(body.Amount, 2, MidpointRounding.AwayFromZero),
                body.BillReference,
                null,
                null);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            return new BillerInquiryResult(
                BillerInquiryOutcome.Failed,
                null,
                null,
                "ELECTROCO_UNAVAILABLE",
                "ElectroCo service could not be reached.");
        }
    }

    public async Task<BillerPaymentResult> PayAsync(
        BillerPaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        var meterNumber = await BillerInputHelper.ResolveFieldValueAsync(
            _catalogService,
            request.ServiceId,
            request.InputValues,
            "meter_number",
            cancellationToken);

        if (string.IsNullOrWhiteSpace(meterNumber))
        {
            return new BillerPaymentResult(
                BillerPaymentOutcome.Refused,
                null,
                "ELECTRO_INVALID_METER",
                "Meter number is required.");
        }

        var client = CreateClient();
        using var timeoutCts = CreateTimeoutCts(cancellationToken);
        using var response = await client.PostAsJsonAsync(
            "/api/v1/bills/pay",
            new ElectroCoV1PayPayload(
                request.ReferenceCode,
                meterNumber.Trim(),
                Math.Round(request.Amount, 2, MidpointRounding.AwayFromZero),
                request.BillerReference),
            JsonOptions,
            timeoutCts.Token);

        if ((int)response.StatusCode >= 500)
            throw new HttpRequestException($"ElectroCo returned server error {(int)response.StatusCode}.");

        if (!response.IsSuccessStatusCode)
        {
            return new BillerPaymentResult(
                BillerPaymentOutcome.Refused,
                null,
                $"ELECTRO_HTTP_{(int)response.StatusCode}",
                "ElectroCo rejected the payment request.");
        }

        var body = await response.Content.ReadFromJsonAsync<ElectroCoV1PayResponse>(
            JsonOptions,
            timeoutCts.Token);

        if (body == null)
            throw new HttpRequestException("ElectroCo returned an empty payment response.");

        return MapOutcome(body.Status, body.BillerReference, body.ErrorCode, body.ErrorMessage);
    }

    public async Task<BillerPaymentResult> QueryStatusAsync(
        string referenceCode,
        CancellationToken cancellationToken = default)
    {
        var client = CreateClient();
        using var timeoutCts = CreateTimeoutCts(cancellationToken);
        using var response = await client.GetAsync(
            $"/api/v1/bills/status/{Uri.EscapeDataString(referenceCode)}",
            timeoutCts.Token);

        if ((int)response.StatusCode >= 500)
            throw new HttpRequestException($"ElectroCo status query returned {(int)response.StatusCode}.");

        if (!response.IsSuccessStatusCode)
        {
            return new BillerPaymentResult(
                BillerPaymentOutcome.Accepted,
                null,
                $"ELECTRO_HTTP_{(int)response.StatusCode}",
                "ElectroCo status could not be confirmed.");
        }

        var body = await response.Content.ReadFromJsonAsync<ElectroCoV1StatusResponse>(
            JsonOptions,
            timeoutCts.Token);

        if (body == null || string.Equals(body.Status, "UNKNOWN", StringComparison.OrdinalIgnoreCase))
        {
            return new BillerPaymentResult(
                BillerPaymentOutcome.Accepted,
                body?.BillerReference,
                body?.ErrorCode,
                body?.ErrorMessage ?? "Payment status is still unknown.");
        }

        return MapOutcome(body.Status, body.BillerReference, body.ErrorCode, body.ErrorMessage);
    }

    private HttpClient CreateClient()
    {
        var client = _httpClientFactory.CreateClient(Code);
        if (client.BaseAddress == null && Uri.TryCreate(_options.BaseUrl, UriKind.Absolute, out var baseUri))
            client.BaseAddress = baseUri;
        return client;
    }

    private CancellationTokenSource CreateTimeoutCts(CancellationToken callerToken)
    {
        var timeoutSeconds = _options.TimeoutSeconds > 0 ? _options.TimeoutSeconds : 10;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        return cts;
    }

    private static BillerPaymentResult MapOutcome(
        string? status,
        string? billerReference,
        string? errorCode,
        string? errorMessage)
        => status?.Trim().ToUpperInvariant() switch
        {
            "CONFIRMED" => new BillerPaymentResult(
                BillerPaymentOutcome.Confirmed,
                billerReference,
                null,
                null),
            "REFUSED" => new BillerPaymentResult(
                BillerPaymentOutcome.Refused,
                billerReference,
                errorCode ?? "ELECTRO_REFUSED",
                errorMessage ?? "ElectroCo refused the payment."),
            _ => new BillerPaymentResult(
                BillerPaymentOutcome.Accepted,
                billerReference,
                errorCode,
                errorMessage)
        };

    private sealed record ElectroCoV1InquirePayload(string MeterNumber);
    private sealed record ElectroCoV1InquireResponse(
        string MeterNumber,
        bool HasOutstandingBill,
        decimal Amount,
        string? BillReference,
        string? ErrorCode,
        string? ErrorMessage);

    private sealed record ElectroCoV1PayPayload(
        string PaymentReference,
        string MeterNumber,
        decimal Amount,
        string? BillReference);

    private sealed record ElectroCoV1PayResponse(
        string PaymentReference,
        string Status,
        string? BillerReference,
        decimal Amount,
        string? ErrorCode,
        string? ErrorMessage);

    private sealed record ElectroCoV1StatusResponse(
        string PaymentReference,
        string Status,
        string? BillerReference,
        string? ErrorCode,
        string? ErrorMessage);
}
