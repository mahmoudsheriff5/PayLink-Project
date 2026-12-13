namespace PayLinkApi.Modules.AccountsWallet.DTOs;

// Contains the customer information returned after successful login.
public record CustomerLoginDto(
    Guid UserId,
    string FullName,
    string Email,
    string Phone,
    string VerificationLevel,
    Guid WalletId
);

// Contains the JWT token, customer information, or login error.
public record LoginResult(
    bool IsSuccess,
    string? AccessToken,
    string? TokenType,
    DateTime? ExpiresAtUtc,
    CustomerLoginDto? Customer,
    string? ErrorCode,
    string? ErrorMessage)
{
    public static LoginResult Success(
        string token,
        DateTime expiresAtUtc,
        CustomerLoginDto customer)
        => new(true, token, "Bearer", expiresAtUtc, customer, null, null);

    public static LoginResult Failure(string code, string message)
        => new(false, null, null, null, null, code, message);
}