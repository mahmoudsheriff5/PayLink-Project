namespace PayLink.Shared.Interfaces;

// Provides the completed-payment count required for customer verification.
public interface IPaymentHistoryService
{
    Task<int> GetCompletedPaymentCountAsync(Guid customerId);
}