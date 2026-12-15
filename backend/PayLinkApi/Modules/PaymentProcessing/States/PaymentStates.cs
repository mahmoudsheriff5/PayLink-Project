namespace PayLinkApi.Modules.PaymentProcessing.States;

public abstract class PaymentStateBase : IPaymentState
{
    private readonly HashSet<PaymentStatus> _allowedTransitions;

    protected PaymentStateBase(PaymentStatus status, params PaymentStatus[] allowedTransitions)
    {
        Status = status;
        _allowedTransitions = new HashSet<PaymentStatus>(allowedTransitions);
    }

    public PaymentStatus Status { get; }

    public bool CanTransitionTo(PaymentStatus nextStatus)
        => _allowedTransitions.Contains(nextStatus);
}

public sealed class InitiatedPaymentState : PaymentStateBase
{
    public InitiatedPaymentState()
        : base(PaymentStatus.Initiated, PaymentStatus.FundsHeld, PaymentStatus.Rejected)
    {
    }
}

public sealed class FundsHeldPaymentState : PaymentStateBase
{
    public FundsHeldPaymentState()
        : base(PaymentStatus.FundsHeld, PaymentStatus.SentToBiller)
    {
    }
}

public sealed class SentToBillerPaymentState : PaymentStateBase
{
    public SentToBillerPaymentState()
        : base(
            PaymentStatus.SentToBiller,
            PaymentStatus.Completed,
            PaymentStatus.Failed,
            PaymentStatus.Unknown)
    {
    }
}

public sealed class UnknownPaymentState : PaymentStateBase
{
    public UnknownPaymentState()
        : base(PaymentStatus.Unknown, PaymentStatus.Completed, PaymentStatus.Failed)
    {
    }
}

public sealed class FailedPaymentState : PaymentStateBase
{
    public FailedPaymentState()
        : base(PaymentStatus.Failed, PaymentStatus.Refunded)
    {
    }
}

public sealed class CompletedPaymentState : PaymentStateBase
{
    public CompletedPaymentState()
        : base(PaymentStatus.Completed)
    {
    }
}

public sealed class RejectedPaymentState : PaymentStateBase
{
    public RejectedPaymentState()
        : base(PaymentStatus.Rejected)
    {
    }
}

public sealed class RefundedPaymentState : PaymentStateBase
{
    public RefundedPaymentState()
        : base(PaymentStatus.Refunded)
    {
    }
}
