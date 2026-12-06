
namespace PayLink.Shared.DTOs;

public record FraudCheckResult(
    // Passed	true when the payment passes all fraud checks; otherwise false and reason explains why it failed.
    bool Passed,
    string? Reason
);
