namespace PayLinkApi.Modules.FraudChecks.DTOs;

// Defines the system limit information returned to administrators.
public record SystemLimitConfigDto(
    Guid Id,
    string VerificationLevel,
    decimal SingleTxMinEgp,
    decimal SingleTxMaxEgp,
    decimal DailyLimitEgp,
    int VelocityMaxCount,
    int VelocityWindowSec,
    int VelocityBlockMin,
    DateTime UpdatedAt
);

// Contains the new limit values submitted by an administrator.
public class UpdateSystemLimitsRequest
{
    public string VerificationLevel { get; set; } = string.Empty;

    public decimal SingleTxMinEgp { get; set; }
    public decimal SingleTxMaxEgp { get; set; }
    public decimal DailyLimitEgp { get; set; }

    public int VelocityMaxCount { get; set; }
    public int VelocityWindowSec { get; set; }
    public int VelocityBlockMin { get; set; }
}