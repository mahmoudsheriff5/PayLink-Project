using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using System.ComponentModel.DataAnnotations;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.DTOs;
using PayLinkApi.Modules.AccountsWallet.Entities;

namespace PayLinkApi.Modules.AccountsWallet.Services;

// Registers customers and authenticates them using hashed passwords and JWT tokens.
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

    // Validates credentials and returns a JWT with the customer's information.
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

        // Finds the account using the normalized email address.
        var user = await _db.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Email == email);

        // Uses the same response for unknown emails and incorrect passwords.
        if (user == null)
        {
            return LoginResult.Failure(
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
            return LoginResult.Failure(
                "INVALID_CREDENTIALS",
                "Email or password is incorrect.");
        }

        // Prevents blocked accounts from logging in.
        if (user.Status != "ACTIVE")
        {
            return LoginResult.Failure(
                "ACCOUNT_BLOCKED",
                "This account is currently blocked.");
        }

        // Retrieves the customer's profile.
        var customer = await _db.Customers
            .AsNoTracking()
            .SingleOrDefaultAsync(c => c.UserId == user.Id);

        if (customer == null)
        {
            return LoginResult.Failure(
                "CUSTOMER_PROFILE_NOT_FOUND",
                "A customer profile could not be found for this account.");
        }

        // Retrieves the customer's wallet to include its ID in the response.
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

        // Generates the signed JWT after all login checks succeed.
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