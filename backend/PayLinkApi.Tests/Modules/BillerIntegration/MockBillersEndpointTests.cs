using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace PayLinkApi.Tests.Modules.BillerIntegration;

public sealed class MockBillersEndpointTests
{
    [Fact]
    public async Task ElectroCoV2_RejectsUnsignedRequests_AndProcessesSignedPiasterRequests()
    {
        await using var host = await StartMockBillersAsync();
        using var client = host.Client;

        string inquireJson = "{\"subscriberMeterNo\":\"MTR-555\"}";
        var unsigned = await client.PostAsync(
            "/api/v2/bills/inquire",
            new StringContent(inquireJson, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);

        using var signedReq = new HttpRequestMessage(HttpMethod.Post, "/api/v2/bills/inquire")
        {
            Content = new StringContent(inquireJson, Encoding.UTF8, "application/json")
        };
        signedReq.Headers.Add(
            "X-ElectroCo-Signature",
            MockBillers.Program.ComputeHmacHex(inquireJson, "electroco-v2-shared-secret"));

        var signedResp = await client.SendAsync(signedReq);
        Assert.Equal(HttpStatusCode.OK, signedResp.StatusCode);

        using var doc = JsonDocument.Parse(await signedResp.Content.ReadAsStringAsync());
        Assert.True(doc.RootElement.GetProperty("hasOutstandingBill").GetBoolean());
        Assert.Equal(12550L, doc.RootElement.GetProperty("amountPiasters").GetInt64());
    }

    [Fact]
    public async Task AquaCoSoap_HandlesInquiryAndRefusesOverpayment()
    {
        await using var host = await StartMockBillersAsync();
        using var client = host.Client;

        string inquireSoap = "<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\"><soap:Body><InquireWaterBillRequest><AccountNo>WTR-200</AccountNo></InquireWaterBillRequest></soap:Body></soap:Envelope>";
        var inquireResp = await client.PostAsync(
            "/soap/water",
            new StringContent(inquireSoap, Encoding.UTF8, "application/xml"));
        Assert.Equal(HttpStatusCode.OK, inquireResp.StatusCode);
        string inquireXml = await inquireResp.Content.ReadAsStringAsync();
        Assert.Contains("<Status>DUE</Status>", inquireXml);
        Assert.Contains("<Amount>180.00</Amount>", inquireXml);

        string overpaySoap = "<PayWaterBillRequest><PaymentReference>PAY-OVER</PaymentReference><AccountNo>WTR-200</AccountNo><PayAmount>250.00</PayAmount></PayWaterBillRequest>";
        var overpayResp = await client.PostAsync(
            "/soap/water",
            new StringContent(overpaySoap, Encoding.UTF8, "application/xml"));
        Assert.Equal(HttpStatusCode.OK, overpayResp.StatusCode);
        string overpayXml = await overpayResp.Content.ReadAsStringAsync();
        Assert.Contains("<Status>REFUSED</Status>", overpayXml);
        Assert.Contains("<ErrorCode>AQUA_ERR_OVERPAY</ErrorCode>", overpayXml);
    }

    [Fact]
    public async Task TopUpNet_Returns202Accepted_AndTracksStatus()
    {
        await using var host = await StartMockBillersAsync();
        using var client = host.Client;

        using var payReq = new HttpRequestMessage(HttpMethod.Post, "/api/topup/pay")
        {
            Content = new StringContent(
                "{\"paymentReference\":\"PAY-T1\",\"msisdn\":\"01012345678\",\"amount\":50.00}",
                Encoding.UTF8,
                "application/json")
        };
        payReq.Headers.Add("X-Mock-Auto-Callback", "false");

        var payResp = await client.SendAsync(payReq);
        Assert.Equal(HttpStatusCode.Accepted, payResp.StatusCode);

        var statusResp = await client.GetAsync("/api/topup/status/PAY-T1");
        Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
        string statusBody = await statusResp.Content.ReadAsStringAsync();
        Assert.Contains("\"status\":\"CONFIRMED\"", statusBody);
    }

    private static async Task<MockBillerHost> StartMockBillersAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddHttpClient("callback");
        builder.Services.AddSingleton<MockBillers.Program.MockBillerState>();

        var app = builder.Build();
        MockBillers.Program.MapMockBillerEndpoints(app);
        await app.StartAsync();

        var baseAddress = new Uri(app.Urls.First());
        return new MockBillerHost(app, new HttpClient { BaseAddress = baseAddress });
    }

    private sealed class MockBillerHost(WebApplication app, HttpClient client) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
