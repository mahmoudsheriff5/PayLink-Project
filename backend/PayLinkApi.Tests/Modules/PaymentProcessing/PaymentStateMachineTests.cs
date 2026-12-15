using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.PaymentProcessing.Entities;
using PayLinkApi.Modules.PaymentProcessing.Services;
using PayLinkApi.Modules.PaymentProcessing.States;

public class PaymentStateMachineTests
{
    [Fact]
    public void States_AllowOnlyTheDefinedTransitions()
    {
        IPaymentState[] states =
        [
            new InitiatedPaymentState(),
            new FundsHeldPaymentState(),
            new SentToBillerPaymentState(),
            new UnknownPaymentState(),
            new FailedPaymentState(),
            new CompletedPaymentState(),
            new RejectedPaymentState(),
            new RefundedPaymentState()
        ];

        var allowedTransitions = new Dictionary<PaymentStatus, PaymentStatus[]>
        {
            [PaymentStatus.Initiated] = [PaymentStatus.FundsHeld, PaymentStatus.Rejected],
            [PaymentStatus.FundsHeld] = [PaymentStatus.SentToBiller],
            [PaymentStatus.SentToBiller] = [PaymentStatus.Completed, PaymentStatus.Failed, PaymentStatus.Unknown],
            [PaymentStatus.Unknown] = [PaymentStatus.Completed, PaymentStatus.Failed],
            [PaymentStatus.Failed] = [PaymentStatus.Refunded],
            [PaymentStatus.Completed] = [],
            [PaymentStatus.Rejected] = [],
            [PaymentStatus.Refunded] = []
        };

        Assert.Equal(Enum.GetValues<PaymentStatus>().Length, states.Length);

        foreach (var state in states)
        {
            foreach (var target in Enum.GetValues<PaymentStatus>())
            {
                Assert.Equal(
                    allowedTransitions[state.Status].Contains(target),
                    state.CanTransitionTo(target));
            }
        }
    }

    [Fact]
    public async Task TransitionAsync_PersistsEachTransitionAndRejectsUnknownRefundAndFinalTransition()
    {
        var connectionString = Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");
        Assert.False(
            string.IsNullOrWhiteSpace(connectionString),
            "PAYLINK_TEST_CONNECTION environment variable is missing.");

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;

        var now = DateTime.UtcNow;
        var paymentId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var suffix = Guid.NewGuid().ToString("N");

        await using (var setupDb = new PayLinkDbContext(options))
        {
            setupDb.Users.Add(new User
            {
                Id = customerId,
                FullName = "Payment State Test Customer",
                Phone = $"013{suffix[..8]}",
                Email = $"payment-state-{suffix}@test.local",
                PasswordHash = "test-hash",
                Status = "ACTIVE",
                CreatedAt = now,
                UpdatedAt = now
            });
            setupDb.Customers.Add(new Customer
            {
                UserId = customerId,
                VerificationLevel = "BASIC"
            });
            setupDb.Wallets.Add(new Wallet
            {
                Id = walletId,
                OwnerUserId = customerId,
                WalletType = "CUSTOMER",
                Currency = "EGP",
                AvailableBalance = 100m,
                HeldBalance = 0m,
                UpdatedAt = now
            });
            setupDb.Payments.Add(new Payment
            {
                Id = paymentId,
                ReferenceCode = $"PAY-{paymentId:N}"[..20],
                IdempotencyKey = $"payment-state-test-{paymentId:N}",
                RequestPayloadHash = new string('0', 64),
                CustomerId = customerId,
                WalletId = walletId,
                ServiceId = Guid.NewGuid(),
                BillAmount = 20m,
                FeeAmount = 2m,
                TotalAmount = 22m,
                Status = "INITIATED",
                CreatedAt = now,
                UpdatedAt = now
            });

            await setupDb.SaveChangesAsync();
        }

        await using (var db = new PayLinkDbContext(options))
        {
            var stateMachine = new PaymentStateMachine(db, CreateStates());

            await stateMachine.TransitionAsync(paymentId, PaymentStatus.FundsHeld, "Funds reserved.");
            await stateMachine.TransitionAsync(paymentId, PaymentStatus.SentToBiller, "Sent to biller.");
            await stateMachine.TransitionAsync(paymentId, PaymentStatus.Unknown, "Biller timed out.");

            await Assert.ThrowsAsync<InvalidPaymentTransitionException>(
                () => stateMachine.TransitionAsync(paymentId, PaymentStatus.Refunded));

            await stateMachine.TransitionAsync(paymentId, PaymentStatus.Completed, "Biller confirmed.");

            await Assert.ThrowsAsync<InvalidPaymentTransitionException>(
                () => stateMachine.TransitionAsync(paymentId, PaymentStatus.Failed));
        }

        await using var verifyDb = new PayLinkDbContext(options);
        var payment = await verifyDb.Payments.AsNoTracking().SingleAsync(p => p.Id == paymentId);
        var history = await verifyDb.PaymentStatusHistory
            .AsNoTracking()
            .Where(item => item.PaymentId == paymentId)
            .ToListAsync();

        Assert.Equal("COMPLETED", payment.Status);
        Assert.Equal(4, history.Count);
        Assert.Contains(history, item =>
            item.FromStatus == "INITIATED" && item.ToStatus == "FUNDS_HELD");
        Assert.Contains(history, item =>
            item.FromStatus == "FUNDS_HELD" && item.ToStatus == "SENT_TO_BILLER");
        Assert.Contains(history, item =>
            item.FromStatus == "SENT_TO_BILLER" && item.ToStatus == "UNKNOWN");
        Assert.Contains(history, item =>
            item.FromStatus == "UNKNOWN" && item.ToStatus == "COMPLETED");
    }

    private static IPaymentState[] CreateStates() =>
    [
        new InitiatedPaymentState(),
        new FundsHeldPaymentState(),
        new SentToBillerPaymentState(),
        new UnknownPaymentState(),
        new FailedPaymentState(),
        new CompletedPaymentState(),
        new RejectedPaymentState(),
        new RefundedPaymentState()
    ];
}
