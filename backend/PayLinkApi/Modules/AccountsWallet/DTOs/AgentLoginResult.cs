
namespace PayLinkApi.Modules.AccountsWallet.DTOs;

// Contains the agent information returned after successful login.
public record AgentLoginDto(
    Guid UserId,
    string FullName,
    string Email,
    string Phone,
    string TerminalId
);

// Contains the agent JWT token, agent information, or login error.
public record AgentLoginResult(
    bool IsSuccess,
    string? AccessToken,
    string? TokenType,
    DateTime? ExpiresAtUtc,
    AgentLoginDto? Agent,
    string? ErrorCode,
    string? ErrorMessage)
{
    public static AgentLoginResult Success(
        string token,
        DateTime expiresAtUtc,
        AgentLoginDto agent)
        => new(true, token, "Bearer", expiresAtUtc,
            agent, null, null);

    public static AgentLoginResult Failure(string code, string message)
        => new(false, null, null, null, null, code, message);
}
