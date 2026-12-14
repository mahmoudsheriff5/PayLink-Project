using PayLink.Shared.DTOs;

namespace PayLink.Shared.Interfaces;

// Defines the operation used to automatically upgrade an eligible customer.
public interface ICustomerVerificationService
{
    Task<WalletResult<decimal>> UpgradeAsync(Guid customerId);
}