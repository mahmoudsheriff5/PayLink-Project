
using PayLink.Shared.DTOs;

namespace PayLink.Shared.Interfaces;

public interface IWalletService
{
    Task<WalletResult<Guid>> WithdrawFundsAsync(
        Guid walletId,
        decimal amount,
        string idempotencyKey);

    Task<WalletResult<Guid>> HoldFundsAsync(
        Guid walletId,
        decimal amount,
        Guid paymentId,
        string idempotencyKey);

    Task<WalletResult<bool>> ReleaseHoldAsync(
        Guid paymentId);

    Task<WalletResult<bool>> SettleHoldAsync(
        Guid paymentId);

    Task<WalletResult<bool>> CreditFeeIncomeAsync(
        Guid paymentId,
        decimal feeAmount);

    Task<WalletResult<bool>> CreditAgentCommissionAsync(
        Guid agentWalletId,
        Guid paymentId,
        decimal commissionAmount);

    Task<WalletResult<bool>> CreditCompletedPaymentRefundAsync(
        Guid walletId,
        Guid paymentId,
        Guid refundRequestId,
        decimal refundAmount);

    Task<WalletResult<WalletBalanceDto>> GetBalanceAsync(
        Guid walletId);
}
