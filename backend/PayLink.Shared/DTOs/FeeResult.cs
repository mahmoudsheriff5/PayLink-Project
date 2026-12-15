namespace PayLink.Shared.DTOs;

// Represents the calculated service fee, final payment total, and whether a promotion waived the fee.
public record FeeResult(
    decimal Fee,
    decimal Total,
    bool PromoApplied
);
