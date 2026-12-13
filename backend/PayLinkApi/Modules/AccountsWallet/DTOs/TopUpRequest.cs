namespace PayLinkApi.Modules.AccountsWallet.DTOs;

// Holds the information required to request a wallet top-up.
public record TopUpRequest(
    Guid WalletId,
    Guid? AgentId,
    decimal Amount,
    string Method,
    string IdempotencyKey,
    bool SimulateDecline = false
);