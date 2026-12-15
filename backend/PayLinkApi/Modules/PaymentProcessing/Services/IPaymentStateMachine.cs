using PayLinkApi.Modules.PaymentProcessing.States;

namespace PayLinkApi.Modules.PaymentProcessing.Services;

public interface IPaymentStateMachine
{
    Task TransitionAsync(
        Guid paymentId,
        PaymentStatus targetStatus,
        string? reason = null,
        Guid? changedByUserId = null,
        CancellationToken cancellationToken = default);
}
