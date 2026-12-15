namespace PayLinkApi.Modules.PaymentProcessing.States;

public interface IPaymentState
{
    PaymentStatus Status { get; }

    bool CanTransitionTo(PaymentStatus nextStatus);
}
