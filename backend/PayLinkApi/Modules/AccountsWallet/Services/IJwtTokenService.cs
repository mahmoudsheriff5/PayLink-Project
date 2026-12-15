
using PayLinkApi.Modules.AccountsWallet.Entities;

namespace PayLinkApi.Modules.AccountsWallet.Services;

// Defines JWT generation for customers, agents, support employees, and administrators.
public interface IJwtTokenService
{
    (string AccessToken, DateTime ExpiresAtUtc) CreateToken(
        User user,
        Customer customer);

    (string AccessToken, DateTime ExpiresAtUtc) CreateAgentToken(
        User user,
        Agent agent);

    (string AccessToken, DateTime ExpiresAtUtc) CreateSupportToken(
        User user,
        SupportEmployee supportEmployee);

    (string AccessToken, DateTime ExpiresAtUtc) CreateAdminToken(
        User user,
        Admin admin);
}
