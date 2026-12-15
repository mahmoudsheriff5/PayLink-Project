
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using System.ComponentModel.DataAnnotations;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.DTOs;
using PayLinkApi.Modules.AccountsWallet.Entities;

namespace PayLinkApi.Modules.AccountsWallet.Services;

// Registers customers and authenticates customers, support employees, and administrators.
public class AuthService : IAuthService
{
    private readonly PayLinkDbContext _db;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly IJwtTokenService _jwtTokenService;

    public AuthService(
        PayLinkDbContext db,
        IPasswordHasher<User> passwordHasher,
        IJwtTokenService jwtTokenService)
    {
        _db = db;
        _passwordHasher = passwordHasher;
        _jwtTokenService = jwtTokenService;
    }

    // Registers a customer, their BASIC profile, and their wallet atomically.
    public async Task<RegistrationResult> RegisterCustomerAsync(RegisterRequest request)
    {
        if (request == null ||
            string.IsNullOrWhiteSpace(request.FullName) ||
            string.IsNullOrWhiteSpace(request.Phone) ||
            string.IsNullOrWhiteSpace(request.Email) ||
            string.IsNullOrWhiteSpace(request.Password) ||
            request.Password.Length < 8)
        {
            return RegistrationResult.Failure(
                "INVALID_INPUT",
                "Please provide valid registration information.");
        }

        var fullName = request.FullName.Trim();
        var phone = request.Phone.Trim();
        var email = request.Email.Trim().ToLowerInvariant();

        if (fullName.Length > 100 ||
            phone.Length > 20 ||
            email.Length > 255 ||
            request.Password.Length > 100 ||
            !new EmailAddressAttribute().IsValid(email))
        {
            return RegistrationResult.Failure(
                "INVALID_INPUT",
                "Please provide valid registration information.");
        }

        if (await _db.Users.AnyAsync(u => u.Email == email))
        {
            return RegistrationResult.Failure(
                "EMAIL_ALREADY_EXISTS",
                "This email is already registered.");
        }

        if (await _db.Users.AnyAsync(u => u.Phone == phone))
        {
            return RegistrationResult.Failure(
                "PHONE_ALREADY_EXISTS",
                "This phone number is already registered.");
        }

        var userId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        var user = new User
        {
            Id = userId,
            FullName = fullName,
            Phone = phone,
            Email = email,
            PasswordHash = string.Empty,
            Status = "ACTIVE",
            CreatedAt = now,
            UpdatedAt = now
        };

        user.PasswordHash = _passwordHasher.HashPassword(user, request.Password);

        var customer = new Customer
        {
            UserId = userId,
            VerificationLevel = "BASIC",
            VelocityBlockedUntil = null,
            ManualBlockReason = null
        };

        var wallet = new Wallet
        {
            Id = walletId,
            OwnerUserId = userId,
            WalletType = "CUSTOMER",
            Currency = "EGP",
            AvailableBalance = 0m,
            HeldBalance = 0m,
            UpdatedAt = now
        };

        await using var transaction = await _db.Database.BeginTransactionAsync();

        try
        {
            _db.Users.Add(user);
            _db.Customers.Add(customer);
            _db.Wallets.Add(wallet);

            await _db.SaveChangesAsync();
            await transaction.CommitAsync();

            return RegistrationResult.Success(userId, walletId);
        }
        catch (DbUpdateException ex) when (IsDuplicateKey(ex))
        {
            await transaction.RollbackAsync();

            return RegistrationResult.Failure(
                "REGISTRATION_CONFLICT",
                "The email or phone number is already registered.");
        }
    }

    // Validates customer credentials and returns a CUSTOMER-role JWT.
    public async Task<LoginResult> LoginAsync(LoginRequest request)
    {
        if (request == null ||
            string.IsNullOrWhiteSpace(request.Email) ||
            string.IsNullOrWhiteSpace(request.Password) ||
            request.Password.Length > 100)
        {
            return LoginResult.Failure(
                "INVALID_INPUT",
                "Please provide a valid email and password.");
        }

        var email = request.Email.Trim().ToLowerInvariant();

        if (email.Length > 255 ||
            !new EmailAddressAttribute().IsValid(email))
        {
            return LoginResult.Failure(
                "INVALID_INPUT",
                "Please provide a valid email and password.");
        }

        var user = await _db.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Email == email);

        if (user == null)
        {
            return LoginResult.Failure(
                "INVALID_CREDENTIALS",
                "Email or password is incorrect.");
        }

        var passwordResult = _passwordHasher.VerifyHashedPassword(
            user,
            user.PasswordHash,
            request.Password);

        if (passwordResult == PasswordVerificationResult.Failed)
        {
            return LoginResult.Failure(
                "INVALID_CREDENTIALS",
                "Email or password is incorrect.");
        }

        if (user.Status != "ACTIVE")
        {
            return LoginResult.Failure(
                "ACCOUNT_BLOCKED",
                "This account is currently blocked.");
        }

        var customer = await _db.Customers
            .AsNoTracking()
            .SingleOrDefaultAsync(c => c.UserId == user.Id);

        if (customer == null)
        {
            return LoginResult.Failure(
                "CUSTOMER_PROFILE_NOT_FOUND",
                "A customer profile could not be found for this account.");
        }

        var wallet = await _db.Wallets
            .AsNoTracking()
            .SingleOrDefaultAsync(w =>
                w.OwnerUserId == user.Id &&
                w.WalletType == "CUSTOMER");

        if (wallet == null)
        {
            return LoginResult.Failure(
                "CUSTOMER_WALLET_NOT_FOUND",
                "A customer wallet could not be found for this account.");
        }

        var token = _jwtTokenService.CreateToken(user, customer);

        var customerInfo = new CustomerLoginDto(
            user.Id,
            user.FullName,
            user.Email,
            user.Phone,
            customer.VerificationLevel,
            wallet.Id);

        return LoginResult.Success(
            token.AccessToken,
            token.ExpiresAtUtc,
            customerInfo);
    }

    // Authenticates an agent and returns an AGENT-role JWT.
    public async Task<AgentLoginResult> AgentLoginAsync(LoginRequest request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Email) ||
            string.IsNullOrWhiteSpace(request.Password) || request.Password.Length > 100)
            return AgentLoginResult.Failure("INVALID_INPUT", "Please provide a valid email and password.");

        var email = request.Email.Trim().ToLowerInvariant();
        if (email.Length > 255 || !new EmailAddressAttribute().IsValid(email))
            return AgentLoginResult.Failure("INVALID_INPUT", "Please provide a valid email and password.");

        var user = await _db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Email == email);
        if (user == null || _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password)
            == PasswordVerificationResult.Failed)
            return AgentLoginResult.Failure("INVALID_CREDENTIALS", "Email or password is incorrect.");

        if (user.Status != "ACTIVE")
            return AgentLoginResult.Failure("ACCOUNT_BLOCKED", "This account is currently blocked.");

        var agent = await _db.Agents.AsNoTracking().SingleOrDefaultAsync(a => a.UserId == user.Id);
        if (agent == null)
            return AgentLoginResult.Failure("AGENT_PROFILE_NOT_FOUND", "An agent profile could not be found for this account.");

        var token = _jwtTokenService.CreateAgentToken(user, agent);
        return AgentLoginResult.Success(token.AccessToken, token.ExpiresAtUtc,
            new AgentLoginDto(user.Id, user.FullName, user.Email, user.Phone, agent.TerminalId));
    }

    // Authenticates a support employee and returns a SUPPORT-role JWT.
    public async Task<SupportLoginResult> SupportLoginAsync(LoginRequest request)
    {
        if (request == null ||
            string.IsNullOrWhiteSpace(request.Email) ||
            string.IsNullOrWhiteSpace(request.Password) ||
            request.Password.Length > 100)
        {
            return SupportLoginResult.Failure(
                "INVALID_INPUT",
                "Please provide a valid email and password.");
        }

        var email = request.Email.Trim().ToLowerInvariant();

        if (email.Length > 255 ||
            !new EmailAddressAttribute().IsValid(email))
        {
            return SupportLoginResult.Failure(
                "INVALID_INPUT",
                "Please provide a valid email and password.");
        }

        // Finds the account using the normalized email address.
        var user = await _db.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Email == email);

        // Uses the same response for unknown emails and incorrect passwords.
        if (user == null)
        {
            return SupportLoginResult.Failure(
                "INVALID_CREDENTIALS",
                "Email or password is incorrect.");
        }

        // Verifies the supplied password against the stored password hash.
        var passwordResult = _passwordHasher.VerifyHashedPassword(
            user,
            user.PasswordHash,
            request.Password);

        if (passwordResult == PasswordVerificationResult.Failed)
        {
            return SupportLoginResult.Failure(
                "INVALID_CREDENTIALS",
                "Email or password is incorrect.");
        }

        // Prevents inactive support accounts from logging in.
        if (user.Status != "ACTIVE")
        {
            return SupportLoginResult.Failure(
                "ACCOUNT_BLOCKED",
                "This account is currently blocked.");
        }

        // Confirms that the authenticated user has a support profile.
        var supportEmployee = await _db.SupportEmployees
            .AsNoTracking()
            .SingleOrDefaultAsync(s => s.UserId == user.Id);

        if (supportEmployee == null)
        {
            return SupportLoginResult.Failure(
                "SUPPORT_PROFILE_NOT_FOUND",
                "A support employee profile could not be found for this account.");
        }

        // Generates a JWT containing the SUPPORT role and support employee ID.
        var token = _jwtTokenService.CreateSupportToken(user, supportEmployee);

        var supportInfo = new SupportEmployeeLoginDto(
            user.Id,
            user.FullName,
            user.Email,
            user.Phone,
            supportEmployee.SupportTier);

        return SupportLoginResult.Success(
            token.AccessToken,
            token.ExpiresAtUtc,
            supportInfo);
    }

    // Authenticates an administrator and returns an ADMIN-role JWT.
    public async Task<AdminLoginResult> AdminLoginAsync(LoginRequest request)
    {
        // Validates the supplied login information.
        if (request == null ||
            string.IsNullOrWhiteSpace(request.Email) ||
            string.IsNullOrWhiteSpace(request.Password) ||
            request.Password.Length > 100)
        {
            return AdminLoginResult.Failure(
                "INVALID_INPUT",
                "Please provide a valid email and password.");
        }

        var email = request.Email.Trim().ToLowerInvariant();

        if (email.Length > 255 ||
            !new EmailAddressAttribute().IsValid(email))
        {
            return AdminLoginResult.Failure(
                "INVALID_INPUT",
                "Please provide a valid email and password.");
        }

        // Finds the account using the normalized email address.
        var user = await _db.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Email == email);

        // Uses the same response for unknown emails and incorrect passwords.
        if (user == null)
        {
            return AdminLoginResult.Failure(
                "INVALID_CREDENTIALS",
                "Email or password is incorrect.");
        }

        // Verifies the supplied password against the stored password hash.
        var passwordResult = _passwordHasher.VerifyHashedPassword(
            user,
            user.PasswordHash,
            request.Password);

        if (passwordResult == PasswordVerificationResult.Failed)
        {
            return AdminLoginResult.Failure(
                "INVALID_CREDENTIALS",
                "Email or password is incorrect.");
        }

        // Prevents inactive administrator accounts from logging in.
        if (user.Status != "ACTIVE")
        {
            return AdminLoginResult.Failure(
                "ACCOUNT_BLOCKED",
                "This account is currently blocked.");
        }

        // Confirms that the authenticated user has an administrator profile.
        var admin = await _db.Admins
            .AsNoTracking()
            .SingleOrDefaultAsync(a => a.UserId == user.Id);

        if (admin == null)
        {
            return AdminLoginResult.Failure(
                "ADMIN_PROFILE_NOT_FOUND",
                "An administrator profile could not be found for this account.");
        }

        // Generates a JWT containing the ADMIN role and administrator ID.
        var token = _jwtTokenService.CreateAdminToken(user, admin);

        var adminInfo = new AdminLoginDto(
            user.Id,
            user.FullName,
            user.Email,
            user.Phone,
            admin.Department);

        return AdminLoginResult.Success(
            token.AccessToken,
            token.ExpiresAtUtc,
            adminInfo);
    }

    // Identifies MySQL duplicate-key errors caused by unique database indexes.
    private static bool IsDuplicateKey(DbUpdateException exception)
    {
        for (var inner = exception.InnerException;
             inner != null;
             inner = inner.InnerException)
        {
            if (inner is MySqlException mysqlException &&
                mysqlException.Number == 1062)
            {
                return true;
            }
        }

        return false;
    }
}
