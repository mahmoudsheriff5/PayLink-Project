using PayLinkApi.Modules.AccountsWallet.Entities;

namespace PayLinkApi.Modules.AccountsWallet.Services;

// Defines the operation used to generate a signed JWT for a customer.
public interface IJwtTokenService
{
    (string AccessToken, DateTime ExpiresAtUtc) CreateToken(
        User user,
        Customer customer);
}