namespace PayLinkApi.Modules.AccountsWallet.DTOs;

public sealed class WithdrawRequest
{
    public Guid WalletId { get; set; }
    public decimal Amount { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
}
