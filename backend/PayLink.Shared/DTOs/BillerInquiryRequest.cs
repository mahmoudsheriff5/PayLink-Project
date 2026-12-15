namespace PayLink.Shared.DTOs;

//Contains the service and customer-provided fields required for a bill inquiry.
public sealed record BillerInquiryRequest(
    Guid ServiceId,
    IReadOnlyDictionary<Guid, string> InputValues);
