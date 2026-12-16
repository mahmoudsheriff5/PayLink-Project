using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Options;
using PayLink.Shared.DTOs;
using PayLinkApi.Modules.BillerCatalog.Services;
using PayLinkApi.Modules.BillerIntegration.Options;

namespace PayLinkApi.Modules.BillerIntegration.Adapters;

// Adapter for AquaCo SOAP/XML water billing integration.
public sealed class AquaCoAdapter : INamedBillerAdapter
{
    public const string Code = "AQUACO";
    private static readonly XNamespace SoapEnv = "http://schemas.xmlsoap.org/soap/envelope/";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly BillerEndpointOptions _options;
    private readonly IBillerCatalogService? _catalogService;

    public AquaCoAdapter(
        IHttpClientFactory httpClientFactory,
        IOptions<BillerIntegrationOptions> options,
        IBillerCatalogService? catalogService = null)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value.AquaCo;
        _catalogService = catalogService;
    }

    public string BillerCode => Code;

    public async Task<BillerInquiryResult> InquireAsync(
        BillerInquiryRequest request,
        CancellationToken cancellationToken = default)
    {
        var accountNo = await BillerInputHelper.ResolveFieldValueAsync(
            _catalogService,
            request.ServiceId,
            request.InputValues,
            "account_number",
            cancellationToken);

        if (string.IsNullOrWhiteSpace(accountNo))
        {
            return new BillerInquiryResult(
                BillerInquiryOutcome.Failed,
                null,
                null,
                "AQUA_ERR_INVALID_ACCOUNT",
                "Water account number is required.");
        }

        try
        {
            var body = new XElement("InquireWaterBillRequest",
                new XElement("AccountNo", accountNo.Trim()));

            using var response = await SendSoapAsync(body, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new BillerInquiryResult(
                    BillerInquiryOutcome.Failed,
                    null,
                    null,
                    $"AQUA_HTTP_{(int)response.StatusCode}",
                    "AquaCo inquiry request failed.");
            }

            var xml = await response.Content.ReadAsStringAsync(cancellationToken);
            var root = XDocument.Parse(xml).Root;
            if (root == null)
            {
                return new BillerInquiryResult(
                    BillerInquiryOutcome.Failed,
                    null,
                    null,
                    "AQUA_INVALID_XML",
                    "AquaCo returned an empty XML response.");
            }

            string status = (GetElementValue(root, "Status") ?? string.Empty).ToUpperInvariant();
            if (status == "NO_DUE")
            {
                return new BillerInquiryResult(
                    BillerInquiryOutcome.NoOutstandingBill,
                    0m,
                    GetElementValue(root, "BillRef"),
                    null,
                    null);
            }

            if (status != "DUE")
            {
                return new BillerInquiryResult(
                    BillerInquiryOutcome.Failed,
                    null,
                    null,
                    GetElementValue(root, "ErrorCode") ?? "AQUA_INQUIRY_FAILED",
                    GetElementValue(root, "ErrorMessage") ?? "AquaCo inquiry failed.");
            }

            if (!decimal.TryParse(
                    GetElementValue(root, "Amount"),
                    NumberStyles.Number,
                    CultureInfo.InvariantCulture,
                    out decimal billAmount) ||
                billAmount <= 0m)
            {
                return new BillerInquiryResult(
                    BillerInquiryOutcome.Failed,
                    null,
                    null,
                    "AQUA_INVALID_AMOUNT",
                    "AquaCo returned an invalid bill amount.");
            }

            return new BillerInquiryResult(
                BillerInquiryOutcome.BillDue,
                Math.Round(billAmount, 2, MidpointRounding.AwayFromZero),
                GetElementValue(root, "BillRef"),
                null,
                null);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or XmlException)
        {
            return new BillerInquiryResult(
                BillerInquiryOutcome.Failed,
                null,
                null,
                "AQUACO_UNAVAILABLE",
                "AquaCo service could not be reached.");
        }
    }

    public async Task<BillerPaymentResult> PayAsync(
        BillerPaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        var accountNo = await BillerInputHelper.ResolveFieldValueAsync(
            _catalogService,
            request.ServiceId,
            request.InputValues,
            "account_number",
            cancellationToken);

        if (string.IsNullOrWhiteSpace(accountNo))
        {
            return new BillerPaymentResult(
                BillerPaymentOutcome.Refused,
                null,
                "AQUA_ERR_INVALID_ACCOUNT",
                "Water account number is required.");
        }

        var body = new XElement("PayWaterBillRequest",
            new XElement("PaymentReference", request.ReferenceCode),
            new XElement("AccountNo", accountNo.Trim()),
            new XElement("PayAmount", request.Amount.ToString("0.00", CultureInfo.InvariantCulture)));

        using var response = await SendSoapAsync(body, cancellationToken);
        if ((int)response.StatusCode >= 500)
            throw new HttpRequestException($"AquaCo returned server error {(int)response.StatusCode}.");

        if (!response.IsSuccessStatusCode)
        {
            return new BillerPaymentResult(
                BillerPaymentOutcome.Refused,
                null,
                $"AQUA_HTTP_{(int)response.StatusCode}",
                "AquaCo rejected the water bill payment.");
        }

        var xml = await response.Content.ReadAsStringAsync(cancellationToken);
        var root = ParseXmlOrThrow(xml);

        return MapXmlOutcome(root);
    }

    public async Task<BillerPaymentResult> QueryStatusAsync(
        string referenceCode,
        CancellationToken cancellationToken = default)
    {
        var body = new XElement("QueryWaterPaymentStatusRequest",
            new XElement("PaymentReference", referenceCode));

        using var response = await SendSoapAsync(body, cancellationToken);
        if ((int)response.StatusCode >= 500)
            throw new HttpRequestException($"AquaCo status query returned {(int)response.StatusCode}.");

        if (!response.IsSuccessStatusCode)
        {
            return new BillerPaymentResult(
                BillerPaymentOutcome.Accepted,
                null,
                $"AQUA_HTTP_{(int)response.StatusCode}",
                "AquaCo status could not be confirmed.");
        }

        var xml = await response.Content.ReadAsStringAsync(cancellationToken);
        var root = ParseXmlOrThrow(xml);
        string status = (GetElementValue(root, "Status") ?? string.Empty).ToUpperInvariant();
        if (status == "UNKNOWN")
        {
            return new BillerPaymentResult(
                BillerPaymentOutcome.Accepted,
                GetElementValue(root, "BillerReference"),
                GetElementValue(root, "ErrorCode"),
                GetElementValue(root, "ErrorMessage") ?? "AquaCo status is unknown.");
        }

        return MapXmlOutcome(root);
    }

    private async Task<HttpResponseMessage> SendSoapAsync(
        XElement bodyPayload,
        CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient(Code);
        if (client.BaseAddress == null && Uri.TryCreate(_options.BaseUrl, UriKind.Absolute, out var baseUri))
            client.BaseAddress = baseUri;

        var envelope = new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement(SoapEnv + "Envelope",
                new XAttribute(XNamespace.Xmlns + "soapenv", SoapEnv),
                new XElement(SoapEnv + "Body", bodyPayload)));

        var timeoutSeconds = _options.TimeoutSeconds > 0 ? _options.TimeoutSeconds : 10;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        using var message = new HttpRequestMessage(HttpMethod.Post, "/soap/water")
        {
            Content = new StringContent(
                envelope.ToString(SaveOptions.DisableFormatting),
                Encoding.UTF8,
                "application/xml")
        };

        return await client.SendAsync(message, timeoutCts.Token);
    }

    private static XElement ParseXmlOrThrow(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            return doc.Root ?? throw new HttpRequestException("AquaCo returned an empty XML root.");
        }
        catch (XmlException ex)
        {
            throw new HttpRequestException("AquaCo returned malformed XML.", ex);
        }
    }

    private static BillerPaymentResult MapXmlOutcome(XElement root)
    {
        string status = (GetElementValue(root, "Status") ?? string.Empty).ToUpperInvariant();
        string? billerRef = GetElementValue(root, "BillerReference");
        string? errorCode = GetElementValue(root, "ErrorCode");
        string? errorMessage = GetElementValue(root, "ErrorMessage");

        return status switch
        {
            "CONFIRMED" => new BillerPaymentResult(BillerPaymentOutcome.Confirmed, billerRef, null, null),
            "REFUSED" => new BillerPaymentResult(
                BillerPaymentOutcome.Refused,
                billerRef,
                errorCode ?? "AQUA_ERR_REFUSED",
                errorMessage ?? "AquaCo refused the payment."),
            _ => new BillerPaymentResult(BillerPaymentOutcome.Accepted, billerRef, errorCode, errorMessage)
        };
    }

    private static string? GetElementValue(XElement parent, string localName)
        => parent.Elements().FirstOrDefault(e => e.Name.LocalName == localName)?.Value.Trim();
}
