using System.Net;
using System.Text;
using PayLink.Shared.DTOs;
using PayLinkApi.Modules.BillerIntegration.Adapters;
using PayLinkApi.Modules.BillerIntegration.Options;

namespace PayLinkApi.Tests.Modules.BillerIntegration;

public sealed class AquaCoAdapterTests
{
    [Fact]
    public async Task InquireAsync_ParsesSoapXmlBillDueResponse()
    {
        string? capturedSoapBody = null;
        var handler = new StubHttpMessageHandler(async (req, _) =>
        {
            capturedSoapBody = await req.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "<InquireWaterBillResponse><Status>DUE</Status><AccountNo>WTR-100</AccountNo><Amount>180.00</Amount><BillRef>AQUA-BILL-100</BillRef></InquireWaterBillResponse>",
                    Encoding.UTF8,
                    "application/xml")
            };
        });

        var adapter = CreateAdapter(handler);
        var result = await adapter.InquireAsync(new BillerInquiryRequest(
            Guid.NewGuid(),
            new Dictionary<Guid, string> { [Guid.NewGuid()] = "WTR-100" }));

        Assert.Equal(BillerInquiryOutcome.BillDue, result.Outcome);
        Assert.Equal(180.00m, result.BillAmount);
        Assert.Equal("AQUA-BILL-100", result.BillerReference);
        Assert.Contains("<AccountNo>WTR-100</AccountNo>", capturedSoapBody);
    }

    [Fact]
    public async Task PayAsync_OverpayXmlResponse_ReturnsRefusedWithErrorCode()
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "<PayWaterBillResponse><PaymentReference>PAY-1</PaymentReference><Status>REFUSED</Status><ErrorCode>AQUA_ERR_OVERPAY</ErrorCode><ErrorMessage>Payment amount exceeds outstanding water bill.</ErrorMessage></PayWaterBillResponse>",
                Encoding.UTF8,
                "application/xml")
        }));

        var adapter = CreateAdapter(handler);
        var result = await adapter.PayAsync(new BillerPaymentRequest(
            Guid.NewGuid(),
            "PAY-1",
            Guid.NewGuid(),
            500m,
            null,
            new Dictionary<Guid, string> { [Guid.NewGuid()] = "WTR-100" }));

        Assert.Equal(BillerPaymentOutcome.Refused, result.Outcome);
        Assert.Equal("AQUA_ERR_OVERPAY", result.ErrorCode);
    }

    [Fact]
    public async Task PayAsync_Server500_ThrowsHttpRequestException()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        var adapter = CreateAdapter(handler);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            adapter.PayAsync(new BillerPaymentRequest(
                Guid.NewGuid(),
                "PAY-500",
                Guid.NewGuid(),
                100m,
                null,
                new Dictionary<Guid, string> { [Guid.NewGuid()] = "WTR-100" })));
    }

    private static AquaCoAdapter CreateAdapter(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler) { BaseAddress = new Uri("http://mock-aquaco.local") };
        var options = Microsoft.Extensions.Options.Options.Create(new BillerIntegrationOptions
        {
            AquaCo = new BillerEndpointOptions { BaseUrl = "http://mock-aquaco.local", TimeoutSeconds = 10 }
        });
        return new AquaCoAdapter(new SingleClientFactory(client), options);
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
