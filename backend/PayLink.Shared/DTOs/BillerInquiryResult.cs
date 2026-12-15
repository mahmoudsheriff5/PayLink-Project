namespace PayLink.Shared.DTOs;

//Describes the outcome returned by a biller for an inquiry.
public enum BillerInquiryOutcome
{
    BillDue,
    NoOutstandingBill,
    Failed
}

//Contains the biller's inquiry outcome and, when due, the verified bill amount.
public sealed record BillerInquiryResult(
    BillerInquiryOutcome Outcome,
    decimal? BillAmount,
    string? BillerReference,
    string? ErrorCode,
    string? ErrorMessage);
