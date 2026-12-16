using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using PayLink.Shared.DTOs;
using PayLinkApi.Modules.BillerCatalog.Services;
using PayLinkApi.Modules.BillerIntegration.Options;

namespace PayLinkApi.Modules.BillerIntegration.Adapters;

// Adapter for TopUpNet asynchronous REST JSON mobile recharge with webhook callbacks.
public sealed class TopUpNetAdapter : INamedBillerAdapter
{
    public const string Code = "TOPUPNET";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly BillerEndpointOptions _options;
    private readonly IBillerCatalogService? _catalogService;

    public TopUpNetAdapter(
        IHttpClientFactory httpClientFactory,
        IOptions<BillerIntegrationOptions> options,
        IBillerCatalogService? catalogService = null)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value.TopUpNet;
        _catalogService = catalogService;
    }

    public string BillerCode => Code;

    public async Task<BillerInquiryResult> InquireAsync(
        BillerInquiryRequest request,
        CancellationToken cancellationToken = default)
    {
        var phoneNumber = await BillerInputHelper.ResolveFieldValueAsync(
            _catalogService,
            request.ServiceId,
            request.InputValues,
            "phone_number",
            cancellationToken);

        if (string.IsNullOrWhiteSpace(phoneNumber))
        {
            return new BillerInquiryResult(
                BillerInquiryOutcome.Failed,
                null,
                null,
                "TOPUP_INVALID_MSISDN",
                "Phone number is required.");
        }

        decimal? requestedAmount = null;
        var amountRaw = await BillerInputHelper.ResolveOptionalFieldValueAsync(
            _catalogService,
            request.ServiceId,
            request.InputValues,
            "recharge_amount",
            cancellationToken);
        if (!string.IsNullOrWhiteSpace(amountRaw) &&
            decimal.TryParse(amountRaw, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsedAmount) &&
            parsedAmount > 0m)
        {
            requestedAmount = parsedAmount;
        }

        try
        {
            var client = CreateClient();
            using var timeoutCts = CreateTimeoutCts(cancellationToken);
            using var response = await client.PostAsJsonAsync(
                "/api/topup/inquire",
                new TopUpInquirePayload(phoneNumber.Trim(), requestedAmount),
                JsonOptions,
                timeoutCts.Token);

            if (!response.IsSuccessStatusCode)
            {
                return new BillerInquiryResult(
                    BillerInquiryOutcome.Failed,
                    null,
                    null,
                    $"TOPUP_HTTP_{(int)response.StatusCode}",
                    "TopUpNet inquiry failed.");
            }

            var body = await response.Content.ReadFromJsonAsync<TopUpInquireResponse>(
                JsonOptions,
                timeoutCts.Token);

            if (body == null)
            {
                return new BillerInquiryResult(
                    BillerInquiryOutcome.Failed,
                    null,
                    null,
                    "TOPUP_EMPTY_RESPONSE",
                    "TopUpNet returned an empty inquiry response.");
            }

            if (!body.Eligible)
            {
                return new BillerInquiryResult(
                    BillerInquiryOutcome.Failed,
                    null,
                    null,
                    body.ErrorCode ?? "TOPUP_NOT_ELIGIBLE",
                    body.ErrorMessage ?? "Mobile number is not eligible.");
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
                "TOPUPNET_UNAVAILABLE",
                "TopUpNet service could not be reached.");
        }
    }

    public async Task<BillerPaymentResult> PayAsync(
        BillerPaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        var phoneNumber = await BillerInputHelper.ResolveFieldValueAsync(
            _catalogService,
            request.ServiceId,
            request.InputValues,
            "phone_number",
            cancellationToken);

        if (string.IsNullOrWhiteSpace(phoneNumber))
        {
            return new BillerPaymentResult(
                BillerPaymentOutcome.Refused,
                null,
                "TOPUP_INVALID_MSISDN",
                "Phone number is required.");
        }

        var client = CreateClient();
        using var timeoutCts = CreateTimeoutCts(cancellationToken);
        using var response = await client.PostAsJsonAsync(
            "/api/topup/pay",
            new TopUpPayPayload(
                request.ReferenceCode,
                phoneNumber.Trim(),
                request.Amount,
                string.IsNullOrWhiteSpace(_options.CallbackUrl) ? null : _options.CallbackUrl),
            JsonOptions,
            timeoutCts.Token);

        if ((int)response.StatusCode >= 500)
            throw new HttpRequestException($"TopUpNet returned server error {(int)response.StatusCode}.");

        if (!response.IsSuccessStatusCode)
        {
            return new BillerPaymentResult(
                BillerPaymentOutcome.Refused,
                null,
                $"TOPUP_HTTP_{(int)response.StatusCode}",
                "TopUpNet rejected the top-up request.");
        }

        var body = await response.Content.ReadFromJsonAsync<TopUpAcceptedResponse>(
            JsonOptions,
            timeoutCts.Token);

        if (response.StatusCode == HttpStatusCode.Accepted ||
            string.Equals(body?.Status, "ACCEPTED", StringComparison.OrdinalIgnoreCase))
        {
            return new BillerPaymentResult(
                BillerPaymentOutcome.Accepted,
                body?.BillerReference,
                null,
                null);
        }

        return MapOutcome(body?.Status, body?.BillerReference, null, null);
    }

    public async Task<BillerPaymentResult> QueryStatusAsync(
        string referenceCode,
        CancellationToken cancellationToken = default)
    {
        var client = CreateClient();
        using var timeoutCts = CreateTimeoutCts(cancellationToken);
        using var response = await client.GetAsync(
            $"/api/topup/status/{Uri.EscapeDataString(referenceCode)}",
            timeoutCts.Token);

        if ((int)response.StatusCode >= 500)
            throw new HttpRequestException($"TopUpNet status query returned {(int)response.StatusCode}.");

        if (!response.IsSuccessStatusCode)
        {
            return new BillerPaymentResult(
                BillerPaymentOutcome.Accepted,
                null,
                $"TOPUP_HTTP_{(int)response.StatusCode}",
                "TopUpNet status could not be confirmed.");
        }

        var body = await response.Content.ReadFromJsonAsync<TopUpStatusResponse>(
            JsonOptions,
            timeoutCts.Token);

        if (body == null)
        {
            return new BillerPaymentResult(
                BillerPaymentOutcome.Accepted,
                null,
                null,
                "Awaiting TopUpNet confirmation.");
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
            "CONFIRMED" => new BillerPaymentResult(BillerPaymentOutcome.Confirmed, billerReference, null, null),
            "REFUSED" => new BillerPaymentResult(
                BillerPaymentOutcome.Refused,
                billerReference,
                errorCode ?? "TOPUP_REFUSED",
                errorMessage ?? "TopUpNet refused the payment."),
            _ => new BillerPaymentResult(BillerPaymentOutcome.Accepted, billerReference, errorCode, errorMessage)
        };

    private sealed record TopUpInquirePayload(string Msisdn, decimal? RequestedAmount);
    private sealed record TopUpInquireResponse(
        string Msisdn,
        bool Eligible,
        decimal Amount,
        string? BillReference,
        string? ErrorCode,
        string? ErrorMessage);

    private sealed record TopUpPayPayload(
        string PaymentReference,
        string Msisdn,
        decimal Amount,
        string? CallbackUrl);

    private sealed record TopUpAcceptedResponse(
        string PaymentReference,
        string Status,
        string? BillerReference);

    private sealed record TopUpStatusResponse(
        string PaymentReference,
        string Status,
        string? BillerReference,
        string? ErrorCode,
        string? ErrorMessage);
}
