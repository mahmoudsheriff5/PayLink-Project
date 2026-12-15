using PayLink.Shared.DTOs;
using PayLinkApi.Modules.PaymentProcessing.DTOs;

namespace PayLinkApi.Modules.PaymentProcessing.Services;

public interface IBillInquiryService
{
    Task<WalletResult<BillInquiryResponseDto>> InquireAsync(
        Guid serviceId,
        IReadOnlyDictionary<Guid, string> inputValues,
        CancellationToken cancellationToken = default);
}
