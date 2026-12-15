namespace PayLinkApi.Modules.PaymentProcessing.States;

public enum PaymentStatus
{
    Initiated,
    FundsHeld,
    SentToBiller,
    Unknown,
    Failed,
    Completed,
    Rejected,
    Refunded
}

public static class PaymentStatusStorage
{
    public static string Format(PaymentStatus status) => status switch
    {
        PaymentStatus.Initiated => "INITIATED",
        PaymentStatus.FundsHeld => "FUNDS_HELD",
        PaymentStatus.SentToBiller => "SENT_TO_BILLER",
        PaymentStatus.Unknown => "UNKNOWN",
        PaymentStatus.Failed => "FAILED",
        PaymentStatus.Completed => "COMPLETED",
        PaymentStatus.Rejected => "REJECTED",
        PaymentStatus.Refunded => "REFUNDED",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown payment status.")
    };

    public static bool TryParse(string? value, out PaymentStatus status)
    {
        switch (value?.Trim().ToUpperInvariant())
        {
            case "INITIATED":
                status = PaymentStatus.Initiated;
                return true;
            case "FUNDS_HELD":
                status = PaymentStatus.FundsHeld;
                return true;
            case "SENT_TO_BILLER":
            case "SENT-TO-BILLER":
            case "SENTTOBILLER":
                status = PaymentStatus.SentToBiller;
                return true;
            case "UNKNOWN":
                status = PaymentStatus.Unknown;
                return true;
            case "FAILED":
                status = PaymentStatus.Failed;
                return true;
            case "COMPLETED":
                status = PaymentStatus.Completed;
                return true;
            case "REJECTED":
                status = PaymentStatus.Rejected;
                return true;
            case "REFUNDED":
                status = PaymentStatus.Refunded;
                return true;
            default:
                status = default;
                return false;
        }
    }
}
