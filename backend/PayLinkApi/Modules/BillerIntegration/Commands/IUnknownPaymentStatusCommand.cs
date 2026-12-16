namespace PayLinkApi.Modules.BillerIntegration.Commands;

// Command abstraction (Command Pattern) for resolving an individual UNKNOWN payment.
public interface IUnknownPaymentStatusCommand
{
    Task<UnknownPaymentRetryOutcome> ExecuteAsync(
        Guid paymentId,
        CancellationToken cancellationToken = default);
}

public enum UnknownPaymentRetryOutcome
{
    Completed,
    FailedAndRefunded,
    Rescheduled,
    Exhausted,
    Skipped
}
