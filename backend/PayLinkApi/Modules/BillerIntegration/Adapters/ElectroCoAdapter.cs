using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using PayLink.Shared.DTOs;
using PayLinkApi.Modules.BillerCatalog.Services;
using PayLinkApi.Modules.BillerIntegration.Options;

namespace PayLinkApi.Modules.BillerIntegration.Adapters;

// Adapter for ElectroCo API v2 (REST JSON with integer piasters and HMAC-SHA256 request signatures).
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
            var payload = new ElectroCoV2InquirePayload(meterNumber.Trim());
            using var response = await SendSignedPostAsync(
                "/api/v2/bills/inquire",
                payload,
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return new BillerInquiryResult(
                    BillerInquiryOutcome.Failed,
                    null,
                    null,
                    $"ELECTRO_HTTP_{(int)response.StatusCode}",
                    "ElectroCo inquiry request failed.");
            }

            var body = await response.Content.ReadFromJsonAsync<ElectroCoV2InquireResponse>(
                JsonOptions,
                cancellationToken);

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

            if (!body.HasOutstandingBill || body.AmountPiasters <= 0)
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
                FromPiasters(body.AmountPiasters),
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

        var payload = new ElectroCoV2PayPayload(
            request.ReferenceCode,
            meterNumber.Trim(),
            ToPiasters(request.Amount),
            request.BillerReference);

        using var response = await SendSignedPostAsync(
            "/api/v2/bills/pay",
            payload,
            cancellationToken);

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

        var body = await response.Content.ReadFromJsonAsync<ElectroCoV2PayResponse>(
            JsonOptions,
            cancellationToken);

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
        using var message = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/v2/bills/status/{Uri.EscapeDataString(referenceCode)}");
        message.Headers.Add(
            "X-ElectroCo-Signature",
            BillerInputHelper.ComputeHmacSha256Hex(referenceCode, _options.Secret));

        using var response = await client.SendAsync(message, timeoutCts.Token);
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

        var body = await response.Content.ReadFromJsonAsync<ElectroCoV2StatusResponse>(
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

    public static long ToPiasters(decimal amountEgp)
        => checked((long)Math.Round(amountEgp * 100m, 0, MidpointRounding.AwayFromZero));

    public static decimal FromPiasters(long amountPiasters)
        => Math.Round(amountPiasters / 100m, 2, MidpointRounding.AwayFromZero);

    private async Task<HttpResponseMessage> SendSignedPostAsync<TPayload>(
        string relativePath,
        TPayload payload,
        CancellationToken cancellationToken)
    {
        var client = CreateClient();
        string json = JsonSerializer.Serialize(payload, JsonOptions);
        string signature = BillerInputHelper.ComputeHmacSha256Hex(json, _options.Secret);

        using var timeoutCts = CreateTimeoutCts(cancellationToken);
        using var message = new HttpRequestMessage(HttpMethod.Post, relativePath)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        message.Headers.Add("X-ElectroCo-Signature", signature);

        return await client.SendAsync(message, timeoutCts.Token);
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

    private sealed record ElectroCoV2InquirePayload(string SubscriberMeterNo);
    private sealed record ElectroCoV2InquireResponse(
        string SubscriberMeterNo,
        bool HasOutstandingBill,
        long AmountPiasters,
        string? BillReference,
        string? ErrorCode,
        string? ErrorMessage);

    private sealed record ElectroCoV2PayPayload(
        string PaymentReference,
        string SubscriberMeterNo,
        long AmountPiasters,
        string? BillReference);

    private sealed record ElectroCoV2PayResponse(
        string PaymentReference,
        string Status,
        string? BillerReference,
        long AmountPiasters,
        string? ErrorCode,
        string? ErrorMessage);

    private sealed record ElectroCoV2StatusResponse(
        string PaymentReference,
        string Status,
        string? BillerReference,
        string? ErrorCode,
        string? ErrorMessage);
}
