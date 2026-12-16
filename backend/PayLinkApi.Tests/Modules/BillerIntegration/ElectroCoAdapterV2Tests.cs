using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using PayLink.Shared.DTOs;
using PayLinkApi.Modules.BillerIntegration.Adapters;
using PayLinkApi.Modules.BillerIntegration.Options;

namespace PayLinkApi.Tests.Modules.BillerIntegration;

public sealed class ElectroCoAdapterV2Tests
{
    [Fact]
    public void PiasterConversion_RoundsAwayFromZeroToTwoDecimals()
    {
        Assert.Equal(12550L, ElectroCoAdapter.ToPiasters(125.50m));
        Assert.Equal(1001L, ElectroCoAdapter.ToPiasters(10.005m));
        Assert.Equal(125.50m, ElectroCoAdapter.FromPiasters(12550L));
    }

    [Fact]
    public async Task InquireAsync_SendsV2PayloadWithHmacSignature_AndConvertsPiastersToEgp()
    {
        string? capturedPath = null;
        string? capturedBody = null;
        string? capturedSig = null;

        var handler = new StubHttpMessageHandler(async (req, _) =>
        {
            capturedPath = req.RequestUri?.AbsolutePath;
            capturedBody = await req.Content!.ReadAsStringAsync();
            capturedSig = req.Headers.GetValues("X-ElectroCo-Signature").SingleOrDefault();

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"subscriberMeterNo\":\"MTR-1001\",\"hasOutstandingBill\":true,\"amountPiasters\":12550,\"billReference\":\"ELC-BILL-1\"}",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var adapter = CreateAdapter(handler, secret: "electroco-v2-shared-secret", timeoutSeconds: 10);
        var result = await adapter.InquireAsync(new BillerInquiryRequest(
            Guid.NewGuid(),
            new Dictionary<Guid, string> { [Guid.NewGuid()] = "MTR-1001" }));

        Assert.Equal(BillerInquiryOutcome.BillDue, result.Outcome);
        Assert.Equal(125.50m, result.BillAmount);
        Assert.Equal("ELC-BILL-1", result.BillerReference);
        Assert.Equal("/api/v2/bills/inquire", capturedPath);
        Assert.Contains("\"subscriberMeterNo\":\"MTR-1001\"", capturedBody);
        Assert.Equal(
            BillerInputHelper.ComputeHmacSha256Hex(capturedBody!, "electroco-v2-shared-secret"),
            capturedSig);
    }

    [Fact]
    public async Task PayAsync_SendsAmountPiastersAndSignature_AndReturnsConfirmed()
    {
        string? capturedBody = null;
        string? capturedSig = null;

        var handler = new StubHttpMessageHandler(async (req, _) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync();
            capturedSig = req.Headers.GetValues("X-ElectroCo-Signature").SingleOrDefault();

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"paymentReference\":\"PAY-1\",\"status\":\"CONFIRMED\",\"billerReference\":\"ELC-PAY-1\",\"amountPiasters\":25075}",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var adapter = CreateAdapter(handler, secret: "electroco-v2-shared-secret", timeoutSeconds: 10);
        var result = await adapter.PayAsync(new BillerPaymentRequest(
            Guid.NewGuid(),
            "PAY-1",
            Guid.NewGuid(),
            250.75m,
            "ELC-BILL-1",
            new Dictionary<Guid, string> { [Guid.NewGuid()] = "MTR-1001" }));

        Assert.Equal(BillerPaymentOutcome.Confirmed, result.Outcome);
        Assert.Equal("ELC-PAY-1", result.BillerReference);
        using var doc = JsonDocument.Parse(capturedBody!);
        Assert.Equal(25075L, doc.RootElement.GetProperty("amountPiasters").GetInt64());
        Assert.Equal("MTR-1001", doc.RootElement.GetProperty("subscriberMeterNo").GetString());
        Assert.Equal(
            BillerInputHelper.ComputeHmacSha256Hex(capturedBody!, "electroco-v2-shared-secret"),
            capturedSig);
    }

    [Fact]
    public async Task PayAsync_WhenTimeoutExpires_ThrowsOperationCanceledException()
    {
        var handler = new StubHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var adapter = CreateAdapter(handler, secret: "secret", timeoutSeconds: 1);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            adapter.PayAsync(new BillerPaymentRequest(
                Guid.NewGuid(),
                "PAY-TIMEOUT",
                Guid.NewGuid(),
                50m,
                null,
                new Dictionary<Guid, string> { [Guid.NewGuid()] = "MTR-1" })));
    }

    private static ElectroCoAdapter CreateAdapter(
        HttpMessageHandler handler,
        string secret,
        int timeoutSeconds)
    {
        var client = new HttpClient(handler) { BaseAddress = new Uri("http://mock-electroco.local") };
        var factory = new SingleClientFactory(client);
        var options = Microsoft.Extensions.Options.Options.Create(new BillerIntegrationOptions
        {
            ElectroCo = new BillerEndpointOptions
            {
                BaseUrl = "http://mock-electroco.local",
                Secret = secret,
                TimeoutSeconds = timeoutSeconds
            }
        });

        return new ElectroCoAdapter(factory, options);
    }

    private sealed class SingleClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
            => handler(request, cancellationToken);
    }
}
