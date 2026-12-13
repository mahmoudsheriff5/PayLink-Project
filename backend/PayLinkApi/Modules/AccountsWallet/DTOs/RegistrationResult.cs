namespace PayLinkApi.Modules.AccountsWallet.DTOs;

// Holds the result of customer registration, including generated IDs or an error.
public record RegistrationResult(
    bool IsSuccess,
    Guid? UserId,
    Guid? WalletId,
    string? VerificationLevel,
    string? ErrorCode,
    string? ErrorMessage)
{
    public static RegistrationResult Success(Guid userId, Guid walletId)
        => new(true, userId, walletId, "BASIC", null, null);

    public static RegistrationResult Failure(string code, string message)
        => new(false, null, null, null, code, message);
}