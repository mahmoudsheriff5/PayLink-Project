using PayLink.Shared.DTOs;

namespace PayLink.Shared.Interfaces;

// Defines the contract for checking whether a customer's payment passes fraud validation.
public interface IFraudCheckService
{
    // 	EvaluateAsync: Evaluates whether a payment passes the fraud checks
    Task<FraudCheckResult> EvaluateAsync(
        Guid customerId,
        decimal totalAmount);
}