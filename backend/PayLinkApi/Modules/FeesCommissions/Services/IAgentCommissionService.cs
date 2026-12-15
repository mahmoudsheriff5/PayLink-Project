using PayLink.Shared.DTOs;

namespace PayLinkApi.Modules.FeesCommissions.Services;

// Calculates and credits agent commissions for completed agent-assisted payments.
public interface IAgentCommissionService
{
    decimal CalculateCommission(decimal feeAmount, decimal commissionRate);

    Task<WalletResult<decimal>> CreditCommissionForCompletedPaymentAsync(
        Guid paymentId,
        CancellationToken cancellationToken = default);
}
