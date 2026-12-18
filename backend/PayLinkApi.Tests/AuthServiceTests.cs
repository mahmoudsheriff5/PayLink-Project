
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.AccountsWallet.DTOs;
using PayLinkApi.Modules.AccountsWallet.Entities;
using PayLinkApi.Modules.AccountsWallet.Services;
using System.ComponentModel.DataAnnotations;
using Xunit;


// Integration tests for customer registration and login.
public class AuthServiceTests
{
    // Creates database options using the isolated MySQL test database.
    private static DbContextOptions<PayLinkDbContext> CreateOptions()
    {
        var connectionString =
            Environment.GetEnvironmentVariable("PAYLINK_TEST_CONNECTION");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        return new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseMySql(
                connectionString!,
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;
    }

    // Creates valid registration information with unique email and phone.
    private static RegisterRequest CreateRequest(
        string? email = null,
        string? phone = null)
    {
        var id = Guid.NewGuid().ToString("N");

        return new RegisterRequest
        {
            FullName = "Registration Test Customer",
            Phone = phone ?? $"010{id[..8]}",
            Email = email ?? $"register-{id}@test.local",
            Password = "StrongPass123!"
        };
    }

    // Returns a fake token for support employee authentication tests.
    public (string AccessToken, DateTime ExpiresAtUtc) CreateSupportToken(
        User user,
        SupportEmployee supportEmployee)
    {
        return ("fake-support-token", DateTime.UtcNow.AddMinutes(30));
    }

    // Provides a predictable token without requiring real JWT configuration.
    // Provides a predictable token without requiring real JWT configuration.
    private sealed class FakeJwtTokenService : IJwtTokenService
    {

        public (string AccessToken, DateTime ExpiresAtUtc) CreateAgentToken(
        User user,
        Agent agent)
        {
            return ("fake-agent-token", DateTime.UtcNow.AddMinutes(30));
        }

        // Returns a predictable fake JWT for administrator authentication tests.
        public (string AccessToken, DateTime ExpiresAtUtc) CreateAdminToken(
            User user,
            Admin admin)
        {
            return ("fake-admin-token", DateTime.UtcNow.AddMinutes(30));
        }
        public (string AccessToken, DateTime ExpiresAtUtc) CreateToken(
            User user,
            Customer customer)
        {
            return ("test-access-token", DateTime.UtcNow.AddMinutes(60));
        }

        // Returns a fake JWT for support employee authentication tests.
        public (string AccessToken, DateTime ExpiresAtUtc) CreateSupportToken(
            User user,
            SupportEmployee supportEmployee)
        {
            return ("fake-support-token", DateTime.UtcNow.AddMinutes(30));
        }
    }

    // Creates the authentication service with a password hasher and fake JWT generator.
    private static AuthService CreateService(PayLinkDbContext db)
    {
        return new AuthService(
            db,
            new PasswordHasher<User>(),
            new FakeJwtTokenService());
    }

    // Creates an administrator account with a hashed password for authentication tests.
    private static async Task<(User User, string Password)> CreateAdminAccountAsync(
        PayLinkDbContext db,
        bool addAdminProfile = true,
        string status = "ACTIVE")
    {
        var id = Guid.NewGuid();
        var password = "AdminPass123!";

        var user = new User
        {
            Id = id,
            FullName = "Admin Test User",
            Phone = $"010{id.ToString("N")[..8]}",
            Email = $"admin-{id:N}@test.local",
            PasswordHash = string.Empty,
            Status = status,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        user.PasswordHash = new PasswordHasher<User>()
            .HashPassword(user, password);

        db.Users.Add(user);

        if (addAdminProfile)
        {
            db.Admins.Add(new Admin
            {
                UserId = user.Id,
                Department = "Operations"
            });
        }

        await db.SaveChangesAsync();

        return (user, password);
    }

    [Fact]
    public async Task RegisterCustomerAsync_ValidRequest_CreatesUserCustomerAndWallet()
    {
        // Registers a new customer using valid information.
        var request = CreateRequest();

        await using var db = new PayLinkDbContext(CreateOptions());

        var service = CreateService(db);

        var result = await service.RegisterCustomerAsync(request);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.NotNull(result.UserId);
        Assert.NotNull(result.WalletId);
        Assert.Equal("BASIC", result.VerificationLevel);

        var userId = result.UserId!.Value;
        var walletId = result.WalletId!.Value;

        // Verifies that the user account was created.
        var user = await db.Users
            .AsNoTracking()
            .SingleAsync(u => u.Id == userId);

        Assert.Equal(request.FullName, user.FullName);
        Assert.Equal(request.Email.ToLowerInvariant(), user.Email);
        Assert.Equal(request.Phone, user.Phone);
        Assert.Equal("ACTIVE", user.Status);

        // Verifies that the password was hashed rather than stored directly.
        Assert.NotEqual(request.Password, user.PasswordHash);

        var hasher = new PasswordHasher<User>();

        var passwordResult = hasher.VerifyHashedPassword(
            user,
            user.PasswordHash,
            request.Password);

        Assert.Equal(
            PasswordVerificationResult.Success,
            passwordResult);

        // Verifies that a BASIC customer profile was created.
        var customer = await db.Customers
            .AsNoTracking()
            .SingleAsync(c => c.UserId == userId);

        Assert.Equal("BASIC", customer.VerificationLevel);

        // Verifies that an empty EGP customer wallet was created.
        var wallet = await db.Wallets
            .AsNoTracking()
            .SingleAsync(w => w.Id == walletId);

        Assert.Equal(userId, wallet.OwnerUserId);
        Assert.Equal("CUSTOMER", wallet.WalletType);
        Assert.Equal("EGP", wallet.Currency);
        Assert.Equal(0m, wallet.AvailableBalance);
        Assert.Equal(0m, wallet.HeldBalance);
    }

    [Fact]
    public async Task RegisterCustomerAsync_DuplicateEmail_ReturnsConflict()
    {
        // Creates an existing customer account.
        var firstRequest = CreateRequest();

        await using var db = new PayLinkDbContext(CreateOptions());

        var service = CreateService(db);

        var firstResult =
            await service.RegisterCustomerAsync(firstRequest);

        Assert.True(firstResult.IsSuccess);

        // Attempts registration with the same email and a different phone.
        var secondRequest = CreateRequest(
            email: firstRequest.Email);

        var secondResult =
            await service.RegisterCustomerAsync(secondRequest);

        Assert.False(secondResult.IsSuccess);
        Assert.Equal(
            "EMAIL_ALREADY_EXISTS",
            secondResult.ErrorCode);

        // Confirms that the duplicate request created no additional user.
        var userCount = await db.Users.CountAsync(
            u => u.Email == firstRequest.Email);

        Assert.Equal(1, userCount);
    }

    [Fact]
    public async Task RegisterCustomerAsync_DuplicatePhone_ReturnsConflict()
    {
        // Creates an existing customer account.
        var firstRequest = CreateRequest();

        await using var db = new PayLinkDbContext(CreateOptions());

        var service = CreateService(db);

        var firstResult =
            await service.RegisterCustomerAsync(firstRequest);

        Assert.True(firstResult.IsSuccess);

        // Attempts registration with the same phone and a different email.
        var secondRequest = CreateRequest(
            phone: firstRequest.Phone);

        var secondResult =
            await service.RegisterCustomerAsync(secondRequest);

        Assert.False(secondResult.IsSuccess);
        Assert.Equal(
            "PHONE_ALREADY_EXISTS",
            secondResult.ErrorCode);

        // Confirms that the duplicate request created no additional user.
        var userCount = await db.Users.CountAsync(
            u => u.Phone == firstRequest.Phone);

        Assert.Equal(1, userCount);
    }

    [Theory]
    [InlineData("", "01012345678", "valid@test.local", "StrongPass123!")]
    [InlineData("Test User", "", "valid@test.local", "StrongPass123!")]
    [InlineData("Test User", "01012345678", "", "StrongPass123!")]
    [InlineData("Test User", "01012345678", "invalid-email", "StrongPass123!")]
    [InlineData("Test User", "01012345678", "valid@test.local", "123")]
    public async Task RegisterCustomerAsync_InvalidInput_ReturnsFailure(
        string fullName,
        string phone,
        string email,
        string password)
    {
        // Generates unique valid identifiers while preserving the invalid field.
        var id = Guid.NewGuid().ToString("N");

        var uniquePhone = string.IsNullOrWhiteSpace(phone)
            ? null
            : $"010{id[..8]}";

        var uniqueEmail =
            !string.IsNullOrWhiteSpace(email) &&
            new EmailAddressAttribute().IsValid(email)
                ? $"invalid-{id}@test.local"
                : null;

        // Attempts registration using the original invalid information.
        var request = new RegisterRequest
        {
            FullName = fullName,
            Phone = uniquePhone ?? phone,
            Email = uniqueEmail ?? email,
            Password = password
        };

        await using var db = new PayLinkDbContext(CreateOptions());

        var service = CreateService(db);

        var result = await service.RegisterCustomerAsync(request);

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_INPUT", result.ErrorCode);

        // Checks whether this specific invalid request created a user.
        var userWasCreated = await db.Users.AnyAsync(u =>
            (uniquePhone != null && u.Phone == uniquePhone) ||
            (uniqueEmail != null && u.Email == uniqueEmail));

        Assert.False(userWasCreated);
    }

    [Fact]
    public async Task LoginAsync_ValidCredentials_ReturnsTokenAndCustomerInfo()
    {
        // Creates a customer account before attempting login.
        var request = CreateRequest();

        await using var db = new PayLinkDbContext(CreateOptions());

        var service = CreateService(db);

        var registration =
            await service.RegisterCustomerAsync(request);

        Assert.True(registration.IsSuccess);

        // Attempts login using the correct credentials.
        var result = await service.LoginAsync(new LoginRequest
        {
            Email = request.Email,
            Password = request.Password
        });

        Assert.True(result.IsSuccess);
        Assert.Equal("test-access-token", result.AccessToken);
        Assert.Equal("Bearer", result.TokenType);
        Assert.NotNull(result.ExpiresAtUtc);

        Assert.NotNull(result.Customer);
        Assert.Equal(registration.UserId!.Value, result.Customer.UserId);
        Assert.Equal(request.FullName, result.Customer.FullName);
        Assert.Equal(request.Email.ToLowerInvariant(), result.Customer.Email);
        Assert.Equal("BASIC", result.Customer.VerificationLevel);
        Assert.Equal(registration.WalletId!.Value, result.Customer.WalletId);
    }

    [Fact]
    public async Task LoginAsync_WrongPassword_ReturnsInvalidCredentials()
    {
        // Creates a customer account.
        var request = CreateRequest();

        await using var db = new PayLinkDbContext(CreateOptions());

        var service = CreateService(db);

        var registration =
            await service.RegisterCustomerAsync(request);

        Assert.True(registration.IsSuccess);

        // Attempts login using an incorrect password.
        var result = await service.LoginAsync(new LoginRequest
        {
            Email = request.Email,
            Password = "WrongPassword123!"
        });

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_CREDENTIALS", result.ErrorCode);
        Assert.Null(result.AccessToken);
    }

    [Fact]
    public async Task LoginAsync_UnknownEmail_ReturnsInvalidCredentials()
    {
        // Creates an email that does not belong to an existing account.
        var request = CreateRequest();

        await using var db = new PayLinkDbContext(CreateOptions());

        var service = CreateService(db);

        var result = await service.LoginAsync(new LoginRequest
        {
            Email = request.Email,
            Password = request.Password
        });

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_CREDENTIALS", result.ErrorCode);
    }

    [Fact]
    public async Task LoginAsync_BlockedAccount_ReturnsAccountBlocked()
    {
        // Creates a customer account.
        var request = CreateRequest();

        await using var db = new PayLinkDbContext(CreateOptions());

        var service = CreateService(db);

        var registration =
            await service.RegisterCustomerAsync(request);

        Assert.True(registration.IsSuccess);

        // Blocks the account in the database.
        var user = await db.Users.SingleAsync(
            u => u.Id == registration.UserId!.Value);

        user.Status = "BLOCKED";

        await db.SaveChangesAsync();

        // Attempts login using the correct credentials.
        var result = await service.LoginAsync(new LoginRequest
        {
            Email = request.Email,
            Password = request.Password
        });

        Assert.False(result.IsSuccess);
        Assert.Equal("ACCOUNT_BLOCKED", result.ErrorCode);
        Assert.Null(result.AccessToken);
    }
    [Fact]
    public async Task AdminLoginAsync_ValidCredentials_ReturnsTokenAndAdminInfo()
    {
        await using var db = new PayLinkDbContext(CreateOptions());

        var (user, password) = await CreateAdminAccountAsync(db);
        var service = CreateService(db);

        var result = await service.AdminLoginAsync(new LoginRequest
        {
            Email = user.Email,
            Password = password
        });

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal("fake-admin-token", result.AccessToken);
        Assert.Equal("Bearer", result.TokenType);
        Assert.NotNull(result.Admin);
        Assert.Equal(user.Id, result.Admin.UserId);
        Assert.Equal(user.FullName, result.Admin.FullName);
        Assert.Equal(user.Email, result.Admin.Email);
        Assert.Equal("Operations", result.Admin.Department);
    }

    [Fact]
    public async Task AdminLoginAsync_WrongPassword_ReturnsInvalidCredentials()
    {
        await using var db = new PayLinkDbContext(CreateOptions());

        var (user, _) = await CreateAdminAccountAsync(db);
        var service = CreateService(db);

        var result = await service.AdminLoginAsync(new LoginRequest
        {
            Email = user.Email,
            Password = "WrongPassword123!"
        });

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_CREDENTIALS", result.ErrorCode);
        Assert.Null(result.AccessToken);
    }

    [Fact]
    public async Task AdminLoginAsync_UnknownEmail_ReturnsInvalidCredentials()
    {
        await using var db = new PayLinkDbContext(CreateOptions());

        var service = CreateService(db);

        var result = await service.AdminLoginAsync(new LoginRequest
        {
            Email = $"unknown-{Guid.NewGuid():N}@test.local",
            Password = "AdminPass123!"
        });

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_CREDENTIALS", result.ErrorCode);
    }

    [Fact]
    public async Task AdminLoginAsync_BlockedAccount_ReturnsAccountBlocked()
    {
        await using var db = new PayLinkDbContext(CreateOptions());

        var (user, password) = await CreateAdminAccountAsync(
            db,
            status: "BLOCKED");

        var service = CreateService(db);

        var result = await service.AdminLoginAsync(new LoginRequest
        {
            Email = user.Email,
            Password = password
        });

        Assert.False(result.IsSuccess);
        Assert.Equal("ACCOUNT_BLOCKED", result.ErrorCode);
    }

    [Fact]
    public async Task AdminLoginAsync_MissingAdminProfile_ReturnsFailure()
    {
        await using var db = new PayLinkDbContext(CreateOptions());

        var (user, password) = await CreateAdminAccountAsync(
            db,
            addAdminProfile: false);

        var service = CreateService(db);

        var result = await service.AdminLoginAsync(new LoginRequest
        {
            Email = user.Email,
            Password = password
        });

        Assert.False(result.IsSuccess);
        Assert.Equal("ADMIN_PROFILE_NOT_FOUND", result.ErrorCode);
    }
}
