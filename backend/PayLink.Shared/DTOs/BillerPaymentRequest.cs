namespace PayLink.Shared.DTOs;

//Contains the payment details and customer fields sent to a biller.
public sealed record BillerPaymentRequest(
    Guid PaymentId,
    string ReferenceCode,
    Guid ServiceId,
    decimal Amount,
    string? BillerReference,
    IReadOnlyDictionary<Guid, string> InputValues);
