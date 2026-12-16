using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PayLink.Shared.DTOs;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.BillerIntegration.Adapters;
using PayLinkApi.Modules.BillerIntegration.Callbacks;
using PayLinkApi.Modules.BillerIntegration.Options;
using PayLinkApi.Modules.PaymentProcessing.DTOs;
using PayLinkApi.Modules.PaymentProcessing.Entities;
using PayLinkApi.Modules.PaymentProcessing.Services;

namespace PayLinkApi.Tests.Modules.BillerIntegration;

public sealed class TopUpNetAdapterAndCallbackTests
{
    private const string CallbackSecret = "topupnet-callback-secret";

    [Fact]
    public async Task PayAsync_ReturnsAcceptedOn202()
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)
        {
            Content = new StringContent(
                "{\"paymentReference\":\"PAY-TOPUP-1\",\"status\":\"ACCEPTED\",\"billerReference\":\"TOPUP-PAY-1\"}",
                Encoding.UTF8,
                "application/json")
        }));

        var client = new HttpClient(handler) { BaseAddress = new Uri("http://mock-topupnet.local") };
        var adapter = new TopUpNetAdapter(
            new SingleClientFactory(client),
            Microsoft.Extensions.Options.Options.Create(new BillerIntegrationOptions
            {
                TopUpNet = new BillerEndpointOptions
                {
                    BaseUrl = "http://mock-topupnet.local",
                    Secret = CallbackSecret,
                    CallbackUrl = "http://api:8080/api/callbacks/topupnet",
                    TimeoutSeconds = 10
                }
            }));

        var result = await adapter.PayAsync(new BillerPaymentRequest(
            Guid.NewGuid(),
            "PAY-TOPUP-1",
            Guid.NewGuid(),
            50m,
            null,
            new Dictionary<Guid, string> { [Guid.NewGuid()] = "01012345678" }));

        Assert.Equal(BillerPaymentOutcome.Accepted, result.Outcome);
        Assert.Equal("TOPUP-PAY-1", result.BillerReference);
    }

    [Fact]
    public async Task HardCase6_DuplicateSuccessCallback_CompletesOnceAndAuditsSecondAttempt()
    {
        await using var db = CreateInMemoryDb();
        var payment = await SeedSentPaymentAsync(db, "PAY-HC6-001");
        var orchestration = new StubPaymentOrchestrationService(db);
        var callbackService = new TopUpNetCallbackService(
            db,
            orchestration,
            new AuditLogService(db),
            Microsoft.Extensions.Options.Options.Create(new BillerIntegrationOptions
            {
                TopUpNet = new BillerEndpointOptions { Secret = CallbackSecret }
            }));

        string body = JsonSerializer.Serialize(new
        {
            paymentReference = payment.ReferenceCode,
            billerReference = "TOPUP-HC6-001",
            status = "success"
        });
        string signature = BillerInputHelper.ComputeHmacSha256Hex(body, CallbackSecret);

        var first = await callbackService.ProcessAsync(body, signature);
        var duplicate = await callbackService.ProcessAsync(body, signature);

        Assert.Equal(200, first.StatusCode);
        Assert.Equal("PROCESSED", first.Result);
        Assert.Equal("COMPLETED", first.PaymentStatus);

        Assert.Equal(200, duplicate.StatusCode);
        Assert.Equal("IGNORED_DUPLICATE", duplicate.Result);
        Assert.Equal("COMPLETED", duplicate.PaymentStatus);

        Assert.Equal(1, orchestration.CompleteCalls);
        Assert.Equal(0, orchestration.FailCalls);
        Assert.Contains(db.AuditLogs, a => a.Action == "CALLBACK_PROCESSED" && a.EntityId == payment.Id);
        Assert.Contains(db.AuditLogs, a => a.Action == "CALLBACK_DUPLICATE_IGNORED" && a.EntityId == payment.Id);
    }

    [Fact]
    public async Task ProcessAsync_ValidFailureCallback_FailsAndRefundsOnce()
    {
        await using var db = CreateInMemoryDb();
        var payment = await SeedSentPaymentAsync(db, "PAY-TOPUP-FAIL");
        var orchestration = new StubPaymentOrchestrationService(db);
        var callbackService = new TopUpNetCallbackService(
            db,
            orchestration,
            new AuditLogService(db),
            Microsoft.Extensions.Options.Options.Create(new BillerIntegrationOptions
            {
                TopUpNet = new BillerEndpointOptions { Secret = CallbackSecret }
            }));

        string body = JsonSerializer.Serialize(new
        {
            paymentReference = payment.ReferenceCode,
            billerReference = "TOPUP-FAIL-REF",
            status = "failed",
            reason = "Carrier rejected recharge"
        });
        string signature = BillerInputHelper.ComputeHmacSha256Hex(body, CallbackSecret);

        var outcome = await callbackService.ProcessAsync(body, signature);

        Assert.Equal(200, outcome.StatusCode);
        Assert.Equal("PROCESSED", outcome.Result);
        Assert.Equal("REFUNDED", outcome.PaymentStatus);
        Assert.Equal(1, orchestration.FailCalls);
    }

    [Fact]
    public async Task ProcessAsync_InvalidSignatureAndUnknownReference_RejectsAndAudits()
    {
        await using var db = CreateInMemoryDb();
        var orchestration = new StubPaymentOrchestrationService(db);
        var callbackService = new TopUpNetCallbackService(
            db,
            orchestration,
            new AuditLogService(db),
            Microsoft.Extensions.Options.Options.Create(new BillerIntegrationOptions
            {
                TopUpNet = new BillerEndpointOptions { Secret = CallbackSecret }
            }));

        string body = JsonSerializer.Serialize(new
        {
            paymentReference = "PAY-MISSING",
            status = "success"
        });

        var badSig = await callbackService.ProcessAsync(body, "invalid-signature");
        Assert.Equal(401, badSig.StatusCode);
        Assert.Equal("INVALID_CALLBACK_SIGNATURE", badSig.ErrorCode);
        Assert.Contains(db.AuditLogs, a => a.Action == "CALLBACK_INVALID_SIGNATURE");

        string validSig = BillerInputHelper.ComputeHmacSha256Hex(body, CallbackSecret);
        var missing = await callbackService.ProcessAsync(body, validSig);
        Assert.Equal(404, missing.StatusCode);
        Assert.Equal("PAYMENT_NOT_FOUND", missing.ErrorCode);
        Assert.Contains(db.AuditLogs, a => a.Action == "CALLBACK_UNKNOWN_PAYMENT");
        Assert.Equal(0, orchestration.CompleteCalls);
    }

    private static PayLinkDbContext CreateInMemoryDb()
    {
        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase($"topup-cb-{Guid.NewGuid():N}")
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        return new PayLinkDbContext(options);
    }

    private static async Task<Payment> SeedSentPaymentAsync(PayLinkDbContext db, string referenceCode)
    {
        var now = DateTime.UtcNow;
        var payment = new Payment
        {
            Id = Guid.NewGuid(),
            ReferenceCode = referenceCode,
            IdempotencyKey = $"idem-{referenceCode}",
            RequestPayloadHash = "hash",
            CustomerId = Guid.NewGuid(),
            WalletId = Guid.NewGuid(),
            ServiceId = Guid.NewGuid(),
            BillAmount = 50m,
            FeeAmount = 1m,
            TotalAmount = 51m,
            Status = "SENT_TO_BILLER",
            CreatedAt = now,
            UpdatedAt = now
        };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();
        return payment;
    }

    private sealed class StubPaymentOrchestrationService(PayLinkDbContext db) : IPaymentOrchestrationService
    {
        public int CompleteCalls { get; private set; }
        public int FailCalls { get; private set; }

        public Task<WalletResult<PaymentResponseDto>> PayAsync(
            Guid actorUserId,
            string actorType,
            Guid customerId,
            Guid? agentId,
            Guid serviceId,
            IReadOnlyDictionary<Guid, string> inputValues,
            string idempotencyKey,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public async Task<WalletResult<PaymentResponseDto>> CompletePaymentAsync(
            string referenceCode,
            CancellationToken cancellationToken = default)
        {
            CompleteCalls++;
            var payment = await db.Payments.SingleAsync(p => p.ReferenceCode == referenceCode, cancellationToken);
            payment.Status = "COMPLETED";
            payment.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return new WalletResult<PaymentResponseDto>(true, ToDto(payment), null, null);
        }

        public async Task<WalletResult<PaymentResponseDto>> FailAndRefundPaymentAsync(
            string referenceCode,
            string reason,
            CancellationToken cancellationToken = default)
        {
            FailCalls++;
            var payment = await db.Payments.SingleAsync(p => p.ReferenceCode == referenceCode, cancellationToken);
            payment.Status = "REFUNDED";
            payment.FailureReason = reason;
            payment.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return new WalletResult<PaymentResponseDto>(true, ToDto(payment), null, null);
        }

        private static PaymentResponseDto ToDto(Payment payment)
            => new(
                payment.Id,
                payment.ReferenceCode,
                payment.Status,
                payment.BillAmount,
                payment.FeeAmount,
                payment.TotalAmount,
                payment.CommissionAmount,
                payment.FailureReason,
                payment.BillerReference,
                new DateTimeOffset(payment.CreatedAt, TimeSpan.Zero),
                new DateTimeOffset(payment.UpdatedAt, TimeSpan.Zero));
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
