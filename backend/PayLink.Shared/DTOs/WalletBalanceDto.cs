
namespace PayLink.Shared.DTOs;

public record WalletBalanceDto(
    Guid WalletId,
    decimal AvailableBalance,
    decimal HeldBalance
);
