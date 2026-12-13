using PayLinkApi.Modules.AccountsWallet.DTOs;

namespace PayLinkApi.Modules.AccountsWallet.Services;

// Defines customer registration and login operations.
public interface IAuthService
{
    Task<RegistrationResult> RegisterCustomerAsync(RegisterRequest request);

    Task<LoginResult> LoginAsync(LoginRequest request);
}