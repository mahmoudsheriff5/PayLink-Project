using PayLink.Shared.DTOs;

namespace PayLink.Shared.Interfaces;

// Defines the support operations used to manually block and unblock customers.
public interface ISupportOperationsService
{
    Task<WalletResult<Guid>> BlockCustomerAsync(
        Guid customerId,
        Guid supportEmployeeId,
        string reason);

    Task<WalletResult<Guid>> UnblockCustomerAsync(
        Guid customerId,
        Guid supportEmployeeId,
        string? reason);
}