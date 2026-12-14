namespace PayLinkApi.Modules.AccountsWallet.DTOs;

// Contains administrator information and authentication results after admin login.
public record AdminLoginDto(
    Guid UserId,
    string FullName,
    string Email,
    string Phone,
    string Department
);

public record AdminLoginResult(
    bool IsSuccess,
    string? AccessToken,
    string? TokenType,
    DateTime? ExpiresAtUtc,
    AdminLoginDto? Admin,
    string? ErrorCode,
    string? ErrorMessage)
{
    public static AdminLoginResult Success(
        string token,
        DateTime expiresAtUtc,
        AdminLoginDto admin)
        => new(true, token, "Bearer", expiresAtUtc, admin, null, null);

    public static AdminLoginResult Failure(
        string code,
        string message)
        => new(false, null, null, null, null, code, message);
}