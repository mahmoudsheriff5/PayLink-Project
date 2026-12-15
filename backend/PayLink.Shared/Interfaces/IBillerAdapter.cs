using PayLink.Shared.DTOs;

namespace PayLink.Shared.Interfaces;

//Defines the operations implemented by a biller integration adapter.
public interface IBillerAdapter
{
    //Inquires a bill using the customer-provided service field values.
    Task<BillerInquiryResult> InquireAsync(
        BillerInquiryRequest request,
        CancellationToken cancellationToken = default);

    //Submits a payment to the biller.
    Task<BillerPaymentResult> PayAsync(
        BillerPaymentRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Queries the biller's latest status for an asynchronously processed payment.</summary>
    Task<BillerPaymentResult> QueryStatusAsync(
        string referenceCode,
        CancellationToken cancellationToken = default);
}
