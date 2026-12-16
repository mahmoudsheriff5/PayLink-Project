using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PayLink.Shared.DTOs;
using PayLink.Shared.Interfaces;
using PayLinkApi.Modules.BillerIntegration.Adapters;
using PayLinkApi.Modules.BillerIntegration.Factories;
using PayLinkApi.Modules.BillerIntegration.Options;

namespace PayLinkApi.Tests.Modules.BillerIntegration;

public sealed class BillerAdapterFactoryAndResilienceTests
{
    [Fact]
    public void Factory_ResolvesBuiltInAdaptersCaseInsensitively_AndThrowsForUnknown()
    {
        var services = new ServiceCollection();
        services.Configure<BillerIntegrationOptions>(_ => { });
        services.AddHttpClient(ElectroCoAdapter.Code);
        services.AddHttpClient(AquaCoAdapter.Code);
        services.AddHttpClient(TopUpNetAdapter.Code);
        services.AddScoped<INamedBillerAdapter, ElectroCoAdapter>();
        services.AddScoped<INamedBillerAdapter, AquaCoAdapter>();
        services.AddScoped<INamedBillerAdapter, TopUpNetAdapter>();
        services.AddScoped<IBillerAdapterFactory, BillerAdapterFactory>();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<IBillerAdapterFactory>();

        Assert.IsType<ElectroCoAdapter>(factory.GetAdapter("electroco"));
        Assert.IsType<AquaCoAdapter>(factory.GetAdapter("AQUACO"));
        Assert.IsType<TopUpNetAdapter>(factory.GetAdapter("TopUpNet"));
        Assert.Throws<KeyNotFoundException>(() => factory.GetAdapter("NON_EXISTENT"));
    }

    [Fact]
    public async Task HardCase8_AddingGasCoAdapterViaDI_WorksWithZeroChangesToFactoryOrOtherAdapters()
    {
        var services = new ServiceCollection();
        services.Configure<BillerIntegrationOptions>(_ => { });
        services.AddHttpClient(ElectroCoAdapter.Code);
        services.AddScoped<INamedBillerAdapter, ElectroCoAdapter>();
        // Register a 4th biller adapter without modifying BillerAdapterFactory or any other module.
        services.AddScoped<INamedBillerAdapter, GasCoAdapter>();
        services.AddScoped<IBillerAdapterFactory, BillerAdapterFactory>();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<IBillerAdapterFactory>();

        var gasAdapter = factory.GetAdapter("GASCO");
        var inquiry = await gasAdapter.InquireAsync(new BillerInquiryRequest(
            Guid.NewGuid(),
            new Dictionary<Guid, string> { [Guid.NewGuid()] = "GAS-9001" }));
        var pay = await gasAdapter.PayAsync(new BillerPaymentRequest(
            Guid.NewGuid(),
            "PAY-GAS-1",
            Guid.NewGuid(),
            inquiry.BillAmount!.Value,
            inquiry.BillerReference,
            new Dictionary<Guid, string> { [Guid.NewGuid()] = "GAS-9001" }));

        Assert.Equal(BillerInquiryOutcome.BillDue, inquiry.Outcome);
        Assert.Equal(75.00m, inquiry.BillAmount);
        Assert.Equal(BillerPaymentOutcome.Confirmed, pay.Outcome);
    }

    [Fact]
    public async Task Nfr03_ElectroCoOutage_DoesNotBlockAquaCoPayments()
    {
        var factory = new BillerAdapterFactory(
        [
            new ElectroCoAdapter(
                new NamedClientFactory(new Dictionary<string, HttpClient>
                {
                    [ElectroCoAdapter.Code] = new HttpClient(new FailingHandler())
                    {
                        BaseAddress = new Uri("http://mock-electroco.local")
                    }
                }),
                Microsoft.Extensions.Options.Options.Create(new BillerIntegrationOptions())),
            new AquaCoAdapter(
                new NamedClientFactory(new Dictionary<string, HttpClient>
                {
                    [AquaCoAdapter.Code] = new HttpClient(new HealthyAquaCoHandler())
                    {
                        BaseAddress = new Uri("http://mock-aquaco.local")
                    }
                }),
                Microsoft.Extensions.Options.Options.Create(new BillerIntegrationOptions()))
        ]);

        var electro = factory.GetAdapter("ELECTROCO");
        var aqua = factory.GetAdapter("AQUACO");

        await Assert.ThrowsAsync<HttpRequestException>(() => electro.PayAsync(new BillerPaymentRequest(
            Guid.NewGuid(),
            "PAY-ELC-DOWN",
            Guid.NewGuid(),
            100m,
            null,
            new Dictionary<Guid, string> { [Guid.NewGuid()] = "MTR-1" })));

        var aquaResult = await aqua.PayAsync(new BillerPaymentRequest(
            Guid.NewGuid(),
            "PAY-AQUA-OK",
            Guid.NewGuid(),
            180m,
            null,
            new Dictionary<Guid, string> { [Guid.NewGuid()] = "WTR-1" }));

        Assert.Equal(BillerPaymentOutcome.Confirmed, aquaResult.Outcome);
    }

    private sealed class GasCoAdapter : INamedBillerAdapter
    {
        public string BillerCode => "GASCO";

        public Task<BillerInquiryResult> InquireAsync(
            BillerInquiryRequest request,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new BillerInquiryResult(
                BillerInquiryOutcome.BillDue,
                75.00m,
                "GAS-BILL-9001",
                null,
                null));

        public Task<BillerPaymentResult> PayAsync(
            BillerPaymentRequest request,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new BillerPaymentResult(
                BillerPaymentOutcome.Confirmed,
                $"GAS-{request.ReferenceCode}",
                null,
                null));

        public Task<BillerPaymentResult> QueryStatusAsync(
            string referenceCode,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new BillerPaymentResult(
                BillerPaymentOutcome.Confirmed,
                $"GAS-{referenceCode}",
                null,
                null));
    }

    private sealed class NamedClientFactory(IReadOnlyDictionary<string, HttpClient> clients) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => clients[name];
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
            => throw new HttpRequestException("ElectroCo is offline.");
    }

    private sealed class HealthyAquaCoHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "<PayWaterBillResponse><PaymentReference>PAY-AQUA-OK</PaymentReference><Status>CONFIRMED</Status><BillerReference>AQUA-OK</BillerReference></PayWaterBillResponse>",
                    Encoding.UTF8,
                    "application/xml")
            });
    }
}
