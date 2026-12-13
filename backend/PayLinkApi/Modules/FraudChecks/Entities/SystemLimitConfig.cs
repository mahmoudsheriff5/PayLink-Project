
namespace PayLinkApi.Modules.FraudChecks.Entities;

// Stores configurable payment amounts, daily limits, and velocity restrictions for an account level.
public class SystemLimitConfig
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string VerificationLevel { get; set; } = string.Empty;

    public decimal SingleTxMinEgp { get; set; }
    public decimal SingleTxMaxEgp { get; set; }
    public decimal DailyLimitEgp { get; set; }

    public int VelocityMaxCount { get; set; }
    public int VelocityWindowSec { get; set; }
    public int VelocityBlockMin { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
