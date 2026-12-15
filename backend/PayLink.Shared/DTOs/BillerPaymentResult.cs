namespace PayLink.Shared.DTOs;

//Describes whether the biller confirmed, refused, or accepted a payment asynchronously.
public enum BillerPaymentOutcome
{
    Confirmed,
    Refused,
    Accepted
}

/// Contains the biller's payment outcome and any returned reference or refusal details.
public sealed record BillerPaymentResult(
    BillerPaymentOutcome Outcome,
    string? BillerReference,
    string? ErrorCode,
    string? ErrorMessage);
