using PayLink.Shared.DTOs;

namespace PayLinkApi.Modules.AccountsWallet.Services;

// Defines the operation for adding money to a customer wallet.
public interface IWalletTopUpService
{
    Task<WalletResult<Guid>> TopUpAsync(
        Guid customerId,
        Guid walletId,
        Guid? agentId,
        decimal amount,
        string method,
        string idempotencyKey,
        bool simulateDecline = false);
}