
namespace PayLinkApi.Modules.AccountsWallet.DTOs;

// Carries an optional reason provided by Support when unblocking a customer.
public record SupportUnblockRequest(string? Reason);
