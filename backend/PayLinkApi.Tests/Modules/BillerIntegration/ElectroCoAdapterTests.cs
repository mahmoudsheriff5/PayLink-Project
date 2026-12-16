using System.Net;
using System.Text;
using System.Text.Json;
using PayLink.Shared.DTOs;
using PayLinkApi.Modules.BillerIntegration.Adapters;
using PayLinkApi.Modules.BillerIntegration.Options;

namespace PayLinkApi.Tests.Modules.BillerIntegration;

public sealed class ElectroCoAdapterTests
{
    [Fact]
    public async Task InquireAsync_SendsV1Payload_AndParsesEgpAmount()
    {
        string? capturedPath = null;
        string? capturedBody = null;

        var handler = new StubHttpMessageHandler(async (req, _) =>
        {
            capturedPath = req.RequestUri?.AbsolutePath;
            capturedBody = await req.Content!.ReadAsStringAsync();

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"meterNumber\":\"MTR-1001\",\"hasOutstandingBill\":true,\"amount\":125.50,\"billReference\":\"ELC-BILL-1\"}",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var adapter = CreateAdapter(handler, timeoutSeconds: 10);
        var result = await adapter.InquireAsync(new BillerInquiryRequest(
            Guid.NewGuid(),
            new Dictionary<Guid, string> { [Guid.NewGuid()] = "MTR-1001" }));

        Assert.Equal(BillerInquiryOutcome.BillDue, result.Outcome);
        Assert.Equal(125.50m, result.BillAmount);
        Assert.Equal("ELC-BILL-1", result.BillerReference);
        Assert.Equal("/api/v1/bills/inquire", capturedPath);
        Assert.Contains("\"meterNumber\":\"MTR-1001\"", capturedBody);
    }

    [Fact]
    public async Task PayAsync_SendsV1Payload_AndReturnsConfirmed()
    {
        string? capturedBody = null;

        var handler = new StubHttpMessageHandler(async (req, _) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync();

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"paymentReference\":\"PAY-1\",\"status\":\"CONFIRMED\",\"billerReference\":\"ELC-PAY-1\",\"amount\":250.75}",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var adapter = CreateAdapter(handler, timeoutSeconds: 10);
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
        Assert.Equal(250.75m, doc.RootElement.GetProperty("amount").GetDecimal());
        Assert.Equal("MTR-1001", doc.RootElement.GetProperty("meterNumber").GetString());
    }

    [Fact]
    public async Task PayAsync_WhenTimeoutExpires_ThrowsOperationCanceledException()
    {
        var handler = new StubHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var adapter = CreateAdapter(handler, timeoutSeconds: 1);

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
        int timeoutSeconds)
    {
        var client = new HttpClient(handler) { BaseAddress = new Uri("http://mock-electroco.local") };
        var factory = new SingleClientFactory(client);
        var options = Microsoft.Extensions.Options.Options.Create(new BillerIntegrationOptions
        {
            ElectroCo = new BillerEndpointOptions
            {
                BaseUrl = "http://mock-electroco.local",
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
