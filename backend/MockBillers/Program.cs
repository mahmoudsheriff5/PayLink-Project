using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace MockBillers;

public partial class Program
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddHttpClient("callback");
        builder.Services.AddSingleton<MockBillerState>();

        var app = builder.Build();
        MapMockBillerEndpoints(app);
        app.Run();
    }

    public static void MapMockBillerEndpoints(WebApplication app)
    {
        var mode = (app.Configuration["MOCK_BILLER_MODE"] ?? "ALL").Trim().ToUpperInvariant();
        var electroCoSecret = app.Configuration["ELECTROCO_HMAC_SECRET"] ?? "electroco-v2-shared-secret";
        var topUpNetSecret = app.Configuration["TOPUPNET_CALLBACK_SECRET"] ?? "topupnet-callback-secret";
        var defaultCallbackUrl = app.Configuration["PAYLINK_CALLBACK_URL"] ?? "http://api:8080/api/callbacks/topupnet";

        if (int.TryParse(app.Configuration["MOCK_DEFAULT_DELAY_MS"], out int configuredDelay))
        {
            var initialState = app.Services.GetRequiredService<MockBillerState>();
            initialState.DefaultDelayMs = Math.Max(0, configuredDelay);
        }
        else if (mode == "AQUACO" && !string.Equals(app.Configuration["MOCK_FAST_MODE"], "true", StringComparison.OrdinalIgnoreCase))
        {
            var initialState = app.Services.GetRequiredService<MockBillerState>();
            initialState.DefaultDelayMs = 2000;
        }

        app.MapGet("/health", () => Results.Ok(new { status = "ok", mode }));

        app.MapPost("/admin/mock-config", (MockConfigUpdate update, MockBillerState state) =>
        {
            if (update.DefaultDelayMs.HasValue)
                state.DefaultDelayMs = Math.Max(0, update.DefaultDelayMs.Value);
            if (update.ForceFail.HasValue)
                state.ForceFail = update.ForceFail.Value;

            return Results.Ok(new { state.DefaultDelayMs, state.ForceFail });
        });

        // ------------------------------------------------------------------
        // 1. ELECTROCO v2 (REST JSON + integer piasters + X-ElectroCo-Signature)
        // ------------------------------------------------------------------
        if (mode is "ALL" or "ELECTROCO")
        {
            app.MapPost("/api/v2/bills/inquire", async (HttpContext ctx, MockBillerState state) =>
            {
                await ApplyMockDelayAsync(ctx, state);

                var body = await ReadBodyAsync(ctx.Request);
                if (!VerifyHmac(body, ctx.Request.Headers["X-ElectroCo-Signature"], electroCoSecret))
                    return Results.Unauthorized();

                var request = JsonSerializer.Deserialize<ElectroCoV2InquireRequest>(body, JsonOptions);
                if (request == null || string.IsNullOrWhiteSpace(request.SubscriberMeterNo))
                    return Results.BadRequest(new { errorCode = "ELECTRO_INVALID_METER", errorMessage = "subscriberMeterNo is required." });

                if (ShouldForceFail(ctx, state) || request.SubscriberMeterNo.StartsWith("err-", StringComparison.OrdinalIgnoreCase))
                {
                    return Results.Ok(new ElectroCoV2InquireResponse(
                        request.SubscriberMeterNo,
                        false,
                        0,
                        null,
                        "ELECTRO_INQUIRY_ERROR",
                        "Simulated ElectroCo inquiry failure."));
                }

                if (string.Equals(request.SubscriberMeterNo, "meter-none", StringComparison.OrdinalIgnoreCase) ||
                    request.SubscriberMeterNo == "0000")
                {
                    return Results.Ok(new ElectroCoV2InquireResponse(
                        request.SubscriberMeterNo,
                        false,
                        0,
                        null,
                        null,
                        null));
                }

                long amountPiasters = string.Equals(request.SubscriberMeterNo, "meter-high", StringComparison.OrdinalIgnoreCase)
                    ? 500000
                    : 12550;

                return Results.Ok(new ElectroCoV2InquireResponse(
                    request.SubscriberMeterNo,
                    true,
                    amountPiasters,
                    $"ELC-BILL-{request.SubscriberMeterNo}",
                    null,
                    null));
            });

            app.MapPost("/api/v2/bills/pay", async (HttpContext ctx, MockBillerState state) =>
            {
                await ApplyMockDelayAsync(ctx, state);

                var body = await ReadBodyAsync(ctx.Request);
                if (!VerifyHmac(body, ctx.Request.Headers["X-ElectroCo-Signature"], electroCoSecret))
                    return Results.Unauthorized();

                var request = JsonSerializer.Deserialize<ElectroCoV2PayRequest>(body, JsonOptions);
                if (request == null ||
                    string.IsNullOrWhiteSpace(request.PaymentReference) ||
                    string.IsNullOrWhiteSpace(request.SubscriberMeterNo) ||
                    request.AmountPiasters <= 0)
                {
                    return Results.BadRequest(new { errorCode = "ELECTRO_INVALID_PAYLOAD", errorMessage = "Invalid ElectroCo v2 pay payload." });
                }

                bool fail = ShouldForceFail(ctx, state) ||
                            request.SubscriberMeterNo.StartsWith("fail-", StringComparison.OrdinalIgnoreCase);

                var status = fail ? "REFUSED" : "CONFIRMED";
                var billerRef = $"ELC-{request.PaymentReference}";
                state.ElectroCoPayments[request.PaymentReference] = new StoredBillerTx(
                    status,
                    billerRef,
                    fail ? "ELECTRO_REFUSED" : null,
                    fail ? "ElectroCo refused the payment." : null);

                return Results.Ok(new ElectroCoV2PayResponse(
                    request.PaymentReference,
                    status,
                    billerRef,
                    request.AmountPiasters,
                    fail ? "ELECTRO_REFUSED" : null,
                    fail ? "ElectroCo refused the payment." : null));
            });

            app.MapGet("/api/v2/bills/status/{paymentReference}", async (
                string paymentReference,
                HttpContext ctx,
                MockBillerState state) =>
            {
                await ApplyMockDelayAsync(ctx, state);

                if (!VerifyHmac(paymentReference, ctx.Request.Headers["X-ElectroCo-Signature"], electroCoSecret))
                    return Results.Unauthorized();

                if (state.ElectroCoPayments.TryGetValue(paymentReference, out var tx))
                {
                    return Results.Ok(new ElectroCoV2StatusResponse(
                        paymentReference,
                        tx.Status,
                        tx.BillerReference,
                        tx.ErrorCode,
                        tx.ErrorMessage));
                }

                return Results.Ok(new ElectroCoV2StatusResponse(
                    paymentReference,
                    "UNKNOWN",
                    null,
                    null,
                    "Payment reference not yet settled."));
            });
        }

        // ------------------------------------------------------------------
        // 2. AQUACO (SOAP-style XML over HTTP)
        // ------------------------------------------------------------------
        if (mode is "ALL" or "AQUACO")
        {
            app.MapPost("/soap/water", async (HttpContext ctx, MockBillerState state) =>
            {
                await ApplyMockDelayAsync(ctx, state);

                var xmlBody = await ReadBodyAsync(ctx.Request);
                if (string.IsNullOrWhiteSpace(xmlBody))
                    return Results.BadRequest("<Error><Code>AQUA_EMPTY_XML</Code></Error>");

                XDocument doc;
                try
                {
                    doc = XDocument.Parse(xmlBody);
                }
                catch
                {
                    return Results.BadRequest("<Error><Code>AQUA_INVALID_XML</Code></Error>");
                }

                var payload = UnwrapSoapBody(doc);
                if (payload == null)
                    return Results.BadRequest("<Error><Code>AQUA_MISSING_BODY</Code></Error>");

                string opName = payload.Name.LocalName;
                if (opName == "InquireWaterBillRequest")
                {
                    string accountNo = GetElementValue(payload, "AccountNo") ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(accountNo))
                    {
                        return XmlResult(new XElement("InquireWaterBillResponse",
                            new XElement("Status", "FAILED"),
                            new XElement("ErrorCode", "AQUA_ERR_INVALID_ACCOUNT"),
                            new XElement("ErrorMessage", "AccountNo is required.")));
                    }

                    if (ShouldForceFail(ctx, state) || accountNo.StartsWith("err-", StringComparison.OrdinalIgnoreCase))
                    {
                        return XmlResult(new XElement("InquireWaterBillResponse",
                            new XElement("Status", "FAILED"),
                            new XElement("ErrorCode", "AQUA_ERR_BILL_NOT_FOUND"),
                            new XElement("ErrorMessage", "Water account could not be verified.")));
                    }

                    if (string.Equals(accountNo, "water-none", StringComparison.OrdinalIgnoreCase))
                    {
                        return XmlResult(new XElement("InquireWaterBillResponse",
                            new XElement("Status", "NO_DUE"),
                            new XElement("Amount", "0.00")));
                    }

                    decimal dueAmount = GetAquaCoDueAmount(accountNo);
                    return XmlResult(new XElement("InquireWaterBillResponse",
                        new XElement("Status", "DUE"),
                        new XElement("AccountNo", accountNo),
                        new XElement("Amount", dueAmount.ToString("0.00", CultureInfo.InvariantCulture)),
                        new XElement("BillRef", $"AQUA-BILL-{accountNo}")));
                }

                if (opName == "PayWaterBillRequest")
                {
                    string paymentReference = GetElementValue(payload, "PaymentReference") ?? string.Empty;
                    string accountNo = GetElementValue(payload, "AccountNo") ?? string.Empty;
                    string amountRaw = GetElementValue(payload, "PayAmount") ?? "0";
                    if (!decimal.TryParse(amountRaw, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal payAmount) ||
                        string.IsNullOrWhiteSpace(paymentReference) ||
                        string.IsNullOrWhiteSpace(accountNo))
                    {
                        return XmlResult(new XElement("PayWaterBillResponse",
                            new XElement("Status", "REFUSED"),
                            new XElement("ErrorCode", "AQUA_ERR_INVALID_REQUEST"),
                            new XElement("ErrorMessage", "Invalid PayWaterBillRequest fields.")));
                    }

                    decimal dueAmount = GetAquaCoDueAmount(accountNo);
                    if (ShouldForceFail(ctx, state) ||
                        accountNo.StartsWith("fail-", StringComparison.OrdinalIgnoreCase))
                    {
                        state.AquaCoPayments[paymentReference] = new StoredBillerTx(
                            "REFUSED",
                            null,
                            "AQUA_ERR_ACCOUNT_REJECTED",
                            "AquaCo rejected the water bill payment.");

                        return XmlResult(new XElement("PayWaterBillResponse",
                            new XElement("PaymentReference", paymentReference),
                            new XElement("Status", "REFUSED"),
                            new XElement("ErrorCode", "AQUA_ERR_ACCOUNT_REJECTED"),
                            new XElement("ErrorMessage", "AquaCo rejected the water bill payment.")));
                    }

                    if (payAmount > dueAmount)
                    {
                        state.AquaCoPayments[paymentReference] = new StoredBillerTx(
                            "REFUSED",
                            null,
                            "AQUA_ERR_OVERPAY",
                            "Payment amount exceeds outstanding water bill.");

                        return XmlResult(new XElement("PayWaterBillResponse",
                            new XElement("PaymentReference", paymentReference),
                            new XElement("Status", "REFUSED"),
                            new XElement("ErrorCode", "AQUA_ERR_OVERPAY"),
                            new XElement("ErrorMessage", "Payment amount exceeds outstanding water bill.")));
                    }

                    string billerRef = $"AQUA-{paymentReference}";
                    state.AquaCoPayments[paymentReference] = new StoredBillerTx(
                        "CONFIRMED",
                        billerRef,
                        null,
                        null);

                    return XmlResult(new XElement("PayWaterBillResponse",
                        new XElement("PaymentReference", paymentReference),
                        new XElement("Status", "CONFIRMED"),
                        new XElement("BillerReference", billerRef)));
                }

                if (opName == "QueryWaterPaymentStatusRequest")
                {
                    string paymentReference = GetElementValue(payload, "PaymentReference") ?? string.Empty;
                    if (state.AquaCoPayments.TryGetValue(paymentReference, out var tx))
                    {
                        return XmlResult(new XElement("QueryWaterPaymentStatusResponse",
                            new XElement("PaymentReference", paymentReference),
                            new XElement("Status", tx.Status),
                            tx.BillerReference != null ? new XElement("BillerReference", tx.BillerReference) : null,
                            tx.ErrorCode != null ? new XElement("ErrorCode", tx.ErrorCode) : null,
                            tx.ErrorMessage != null ? new XElement("ErrorMessage", tx.ErrorMessage) : null));
                    }

                    return XmlResult(new XElement("QueryWaterPaymentStatusResponse",
                        new XElement("PaymentReference", paymentReference),
                        new XElement("Status", "UNKNOWN"),
                        new XElement("ErrorMessage", "Payment not found in AquaCo ledger.")));
                }

                return Results.BadRequest("<Error><Code>AQUA_UNSUPPORTED_OPERATION</Code></Error>");
            });
        }

        // ------------------------------------------------------------------
        // 3. TOPUPNET (Async REST JSON + Signed Callbacks)
        // ------------------------------------------------------------------
        if (mode is "ALL" or "TOPUPNET")
        {
            app.MapPost("/api/topup/inquire", async (HttpContext ctx, MockBillerState state) =>
            {
                await ApplyMockDelayAsync(ctx, state);

                var request = await JsonSerializer.DeserializeAsync<TopUpInquireRequest>(ctx.Request.Body, JsonOptions);
                if (request == null || string.IsNullOrWhiteSpace(request.Msisdn))
                    return Results.BadRequest(new { errorCode = "TOPUP_INVALID_MSISDN", errorMessage = "msisdn is required." });

                if (ShouldForceFail(ctx, state) || request.Msisdn == "01000000000")
                {
                    return Results.Ok(new TopUpInquireResponse(
                        request.Msisdn,
                        false,
                        0m,
                        null,
                        "TOPUP_NOT_ELIGIBLE",
                        "Phone number is not eligible for recharge."));
                }

                decimal amount = request.RequestedAmount is > 0m ? request.RequestedAmount.Value : 50.00m;
                return Results.Ok(new TopUpInquireResponse(
                    request.Msisdn,
                    true,
                    Math.Round(amount, 2, MidpointRounding.AwayFromZero),
                    $"TOPUP-QUOTE-{request.Msisdn}",
                    null,
                    null));
            });

            app.MapPost("/api/topup/pay", async (
                HttpContext ctx,
                MockBillerState state,
                IHttpClientFactory httpClientFactory) =>
            {
                await ApplyMockDelayAsync(ctx, state);

                var request = await JsonSerializer.DeserializeAsync<TopUpPayRequest>(ctx.Request.Body, JsonOptions);
                if (request == null ||
                    string.IsNullOrWhiteSpace(request.PaymentReference) ||
                    string.IsNullOrWhiteSpace(request.Msisdn) ||
                    request.Amount <= 0m)
                {
                    return Results.BadRequest(new { errorCode = "TOPUP_INVALID_PAYLOAD", errorMessage = "Invalid TopUpNet pay payload." });
                }

                bool willFail = ShouldForceFail(ctx, state) ||
                                request.Msisdn.StartsWith("019", StringComparison.Ordinal);
                string finalStatus = willFail ? "REFUSED" : "CONFIRMED";
                string callbackStatus = willFail ? "failed" : "success";
                string billerRef = $"TOPUP-{request.PaymentReference}";

                state.TopUpPayments[request.PaymentReference] = new StoredBillerTx(
                    finalStatus,
                    billerRef,
                    willFail ? "TOPUP_CARRIER_FAILED" : null,
                    willFail ? "Mobile operator rejected top-up." : null);

                bool autoCallback = !string.Equals(
                    ctx.Request.Headers["X-Mock-Auto-Callback"],
                    "false",
                    StringComparison.OrdinalIgnoreCase);

                if (autoCallback)
                {
                    string targetCallbackUrl = string.IsNullOrWhiteSpace(request.CallbackUrl)
                        ? defaultCallbackUrl
                        : request.CallbackUrl;

                    var callbackPayload = new TopUpCallbackPayload(
                        request.PaymentReference,
                        billerRef,
                        callbackStatus,
                        willFail ? "Mobile operator rejected top-up." : null);

                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(200);
                        await SendSignedCallbackAsync(httpClientFactory, targetCallbackUrl, callbackPayload, topUpNetSecret);
                    });
                }

                return Results.Accepted(
                    $"/api/topup/status/{request.PaymentReference}",
                    new TopUpAcceptedResponse(request.PaymentReference, "ACCEPTED", billerRef));
            });

            app.MapGet("/api/topup/status/{paymentReference}", async (
                string paymentReference,
                HttpContext ctx,
                MockBillerState state) =>
            {
                await ApplyMockDelayAsync(ctx, state);

                if (state.TopUpPayments.TryGetValue(paymentReference, out var tx))
                {
                    return Results.Ok(new TopUpStatusResponse(
                        paymentReference,
                        tx.Status,
                        tx.BillerReference,
                        tx.ErrorCode,
                        tx.ErrorMessage));
                }

                return Results.Ok(new TopUpStatusResponse(
                    paymentReference,
                    "ACCEPTED",
                    null,
                    null,
                    "Awaiting operator settlement."));
            });

            app.MapPost("/api/topup/trigger-duplicate-callback", async (
                TriggerDuplicateCallbackRequest request,
                IHttpClientFactory httpClientFactory) =>
            {
                string targetCallbackUrl = string.IsNullOrWhiteSpace(request.CallbackUrl)
                    ? defaultCallbackUrl
                    : request.CallbackUrl;

                var payload = new TopUpCallbackPayload(
                    request.PaymentReference,
                    request.BillerReference ?? $"TOPUP-{request.PaymentReference}",
                    request.Status ?? "success",
                    request.Reason);

                int firstStatus = await SendSignedCallbackAsync(httpClientFactory, targetCallbackUrl, payload, topUpNetSecret);
                int secondStatus = await SendSignedCallbackAsync(httpClientFactory, targetCallbackUrl, payload, topUpNetSecret);

                return Results.Ok(new { firstStatus, secondStatus });
            });
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private static async Task ApplyMockDelayAsync(HttpContext ctx, MockBillerState state)
    {
        int delayMs = state.DefaultDelayMs;
        if (ctx.Request.Headers.TryGetValue("X-Mock-Delay-Ms", out var headerVal) &&
            int.TryParse(headerVal, out int requestedDelay) &&
            requestedDelay >= 0)
        {
            delayMs = requestedDelay;
        }

        if (delayMs > 0)
            await Task.Delay(delayMs, ctx.RequestAborted);
    }

    private static bool ShouldForceFail(HttpContext ctx, MockBillerState state)
        => state.ForceFail ||
           string.Equals(ctx.Request.Headers["X-Mock-Fail"], "true", StringComparison.OrdinalIgnoreCase);

    private static async Task<string> ReadBodyAsync(HttpRequest request)
    {
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    private static bool VerifyHmac(string payload, string? providedHex, string secret)
    {
        if (string.IsNullOrWhiteSpace(providedHex))
            return false;

        string expectedHex = ComputeHmacHex(payload, secret);
        byte[] expectedBytes = Encoding.UTF8.GetBytes(expectedHex);
        byte[] actualBytes = Encoding.UTF8.GetBytes(providedHex.Trim().ToLowerInvariant());

        return expectedBytes.Length == actualBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }

    public static string ComputeHmacHex(string payload, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        byte[] hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task<int> SendSignedCallbackAsync(
        IHttpClientFactory httpClientFactory,
        string callbackUrl,
        TopUpCallbackPayload payload,
        string secret)
    {
        try
        {
            var client = httpClientFactory.CreateClient("callback");
            string json = JsonSerializer.Serialize(payload, JsonOptions);
            using var message = new HttpRequestMessage(HttpMethod.Post, callbackUrl)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            message.Headers.Add("X-TopUpNet-Signature", ComputeHmacHex(json, secret));
            using var response = await client.SendAsync(message);
            return (int)response.StatusCode;
        }
        catch
        {
            return 0;
        }
    }

    private static XElement? UnwrapSoapBody(XDocument doc)
    {
        var root = doc.Root;
        if (root == null)
            return null;

        if (root.Name.LocalName == "Envelope")
        {
            var body = root.Elements().FirstOrDefault(e => e.Name.LocalName == "Body");
            return body?.Elements().FirstOrDefault();
        }

        return root;
    }

    private static string? GetElementValue(XElement parent, string localName)
        => parent.Elements().FirstOrDefault(e => e.Name.LocalName == localName)?.Value.Trim();

    private static decimal GetAquaCoDueAmount(string accountNo)
        => string.Equals(accountNo, "water-high", StringComparison.OrdinalIgnoreCase)
            ? 5000.00m
            : 180.00m;

    private static IResult XmlResult(XElement root)
        => Results.Content(
            new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root).ToString(SaveOptions.DisableFormatting),
            "application/xml",
            Encoding.UTF8);

    public sealed class MockBillerState
    {
        public int DefaultDelayMs { get; set; }
        public bool ForceFail { get; set; }
        public ConcurrentDictionary<string, StoredBillerTx> ElectroCoPayments { get; } = new(StringComparer.Ordinal);
        public ConcurrentDictionary<string, StoredBillerTx> AquaCoPayments { get; } = new(StringComparer.Ordinal);
        public ConcurrentDictionary<string, StoredBillerTx> TopUpPayments { get; } = new(StringComparer.Ordinal);
    }

    public sealed record StoredBillerTx(string Status, string? BillerReference, string? ErrorCode, string? ErrorMessage);
    public sealed record MockConfigUpdate(int? DefaultDelayMs, bool? ForceFail);
    public sealed record ElectroCoV2InquireRequest(string SubscriberMeterNo);
    public sealed record ElectroCoV2InquireResponse(string SubscriberMeterNo, bool HasOutstandingBill, long AmountPiasters, string? BillReference, string? ErrorCode, string? ErrorMessage);
    public sealed record ElectroCoV2PayRequest(string PaymentReference, string SubscriberMeterNo, long AmountPiasters, string? BillReference);
    public sealed record ElectroCoV2PayResponse(string PaymentReference, string Status, string? BillerReference, long AmountPiasters, string? ErrorCode, string? ErrorMessage);
    public sealed record ElectroCoV2StatusResponse(string PaymentReference, string Status, string? BillerReference, string? ErrorCode, string? ErrorMessage);
    public sealed record TopUpInquireRequest(string Msisdn, decimal? RequestedAmount);
    public sealed record TopUpInquireResponse(string Msisdn, bool Eligible, decimal Amount, string? BillReference, string? ErrorCode, string? ErrorMessage);
    public sealed record TopUpPayRequest(string PaymentReference, string Msisdn, decimal Amount, string? CallbackUrl);
    public sealed record TopUpAcceptedResponse(string PaymentReference, string Status, string BillerReference);
    public sealed record TopUpStatusResponse(string PaymentReference, string Status, string? BillerReference, string? ErrorCode, string? ErrorMessage);
    public sealed record TopUpCallbackPayload(string PaymentReference, string BillerReference, string Status, string? Reason);
    public sealed record TriggerDuplicateCallbackRequest(string PaymentReference, string? CallbackUrl, string? BillerReference, string? Status, string? Reason);
}
