namespace PayLinkApi.Modules.FeesCommissions.Entities;

// Stores the pricing strategy and parameters configured for a biller service.
public class FeeRule
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ServiceId { get; set; }
    public string FeeType { get; set; } = string.Empty;

    public decimal? FixedAmount { get; set; }
    public decimal? PercentageRate { get; set; }
    public decimal? MinFee { get; set; }
    public decimal? TierThreshold { get; set; }
    public decimal? TierLowFee { get; set; }
    public decimal? TierHighFee { get; set; }

    public bool IsActive { get; set; } = true;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
