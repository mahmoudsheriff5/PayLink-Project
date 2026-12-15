namespace PayLinkApi.Modules.PaymentProcessing.States;

public sealed class InvalidPaymentTransitionException : InvalidOperationException
{
    public InvalidPaymentTransitionException(string currentStatus, string targetStatus)
        : base($"Payment cannot transition from '{currentStatus}' to '{targetStatus}'.")
    {
        CurrentStatus = currentStatus;
        TargetStatus = targetStatus;
    }

    public string CurrentStatus { get; }

    public string TargetStatus { get; }
}
