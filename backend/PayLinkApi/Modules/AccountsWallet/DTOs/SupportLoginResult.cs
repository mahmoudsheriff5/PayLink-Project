namespace PayLinkApi.Modules.AccountsWallet.DTOs;

// Contains the support employee information returned after successful login.
public record SupportEmployeeLoginDto(
    Guid UserId,
    string FullName,
    string Email,
    string Phone,
    string SupportTier
);

// Contains the support JWT token, employee information, or login error.
public record SupportLoginResult(
    bool IsSuccess,
    string? AccessToken,
    string? TokenType,
    DateTime? ExpiresAtUtc,
    SupportEmployeeLoginDto? SupportEmployee,
    string? ErrorCode,
    string? ErrorMessage)
{
    public static SupportLoginResult Success(
        string token,
        DateTime expiresAtUtc,
        SupportEmployeeLoginDto supportEmployee)
        => new(true, token, "Bearer", expiresAtUtc,
            supportEmployee, null, null);

    public static SupportLoginResult Failure(string code, string message)
        => new(false, null, null, null, null, code, message);
}