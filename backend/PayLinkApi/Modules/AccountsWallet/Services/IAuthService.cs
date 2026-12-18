using PayLinkApi.Modules.AccountsWallet.DTOs;

namespace PayLinkApi.Modules.AccountsWallet.Services;

// Defines customer registration, customer login, support login, and admin login.
public interface IAuthService
{
    Task<RegistrationResult> RegisterCustomerAsync(RegisterRequest request);

    Task<LoginResult> LoginAsync(LoginRequest request);

    Task<AgentLoginResult> AgentLoginAsync(LoginRequest request);

    Task<SupportLoginResult> SupportLoginAsync(LoginRequest request);

    Task<AdminLoginResult> AdminLoginAsync(LoginRequest request);
}