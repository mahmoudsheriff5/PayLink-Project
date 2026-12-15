using PayLink.Shared.DTOs;

namespace PayLink.Shared.Interfaces;

// Calculates service fees and total payment amounts using configured rules and active promotions.
public interface IFeeCalculatorService
{
    Task<FeeResult> CalculateAsync(
        Guid serviceId,
        decimal billAmount,
        DateTime utcNow,
        Guid? billerId = null,
        CancellationToken cancellationToken = default);
}
