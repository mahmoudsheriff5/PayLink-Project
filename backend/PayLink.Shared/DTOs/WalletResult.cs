
namespace PayLink.Shared.DTOs;

public record WalletResult<T>(
    bool IsSuccess,
    T? Data,
    string? ErrorCode,
    string? ErrorMessage
);
