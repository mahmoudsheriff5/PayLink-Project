
using Microsoft.IdentityModel.Tokens;
using PayLinkApi.Modules.AccountsWallet.Entities;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace PayLinkApi.Modules.AccountsWallet.Services;

// Generates signed JWT access tokens for customers, support employees, and administrators.
public class JwtTokenService : IJwtTokenService
{
    private readonly byte[] _signingKey;
    private readonly string _issuer;
    private readonly string _audience;
    private readonly int _expirationMinutes;

    public JwtTokenService(IConfiguration configuration)
    {
        var secret = configuration["Jwt:Secret"]
            ?? throw new InvalidOperationException("JWT secret is missing.");

        try
        {
            _signingKey = Convert.FromBase64String(secret);
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException("JWT secret must be valid Base64.", ex);
        }

        if (_signingKey.Length < 32)
            throw new InvalidOperationException("JWT secret must contain at least 32 bytes.");

        _issuer = configuration["Jwt:Issuer"]
            ?? throw new InvalidOperationException("JWT issuer is missing.");

        _audience = configuration["Jwt:Audience"]
            ?? throw new InvalidOperationException("JWT audience is missing.");

        if (!int.TryParse(configuration["Jwt:ExpirationMinutes"], out _expirationMinutes) ||
            _expirationMinutes < 1 ||
            _expirationMinutes > 1440)
        {
            throw new InvalidOperationException(
                "JWT expiration must be between 1 and 1440 minutes.");
        }
    }

    // Generates a JWT containing the customer's identity and CUSTOMER role.
    public (string AccessToken, DateTime ExpiresAtUtc) CreateToken(
        User user,
        Customer customer)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new("name", user.FullName),
            new("role", "CUSTOMER"),
            new("customer_id", customer.UserId.ToString()),
            new("verification_level", customer.VerificationLevel),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        return GenerateToken(claims);
    }

    // Generates a JWT containing the agent's identity and AGENT role.
    public (string AccessToken, DateTime ExpiresAtUtc) CreateAgentToken(User user, Agent agent)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new("name", user.FullName),
            new("role", "AGENT"),
            new("agent_id", agent.UserId.ToString()),
            new("terminal_id", agent.TerminalId),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        return GenerateToken(claims);
    }

    // Generates a JWT containing the support employee's identity and SUPPORT role.
    public (string AccessToken, DateTime ExpiresAtUtc) CreateSupportToken(
        User user,
        SupportEmployee supportEmployee)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new("name", user.FullName),
            new("role", "SUPPORT"),
            new("support_employee_id", supportEmployee.UserId.ToString()),
            new("support_tier", supportEmployee.SupportTier),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        return GenerateToken(claims);
    }

    // Generates a JWT containing the administrator's identity and ADMIN role.
    public (string AccessToken, DateTime ExpiresAtUtc) CreateAdminToken(
        User user,
        Admin admin)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new("name", user.FullName),
            new("role", "ADMIN"),
            new("admin_id", admin.UserId.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        return GenerateToken(claims);
    }

    // Signs the supplied claims and returns the generated JWT and expiration time.
    private (string AccessToken, DateTime ExpiresAtUtc) GenerateToken(
        List<Claim> claims)
    {
        var now = DateTime.UtcNow;
        var expiresAt = now.AddMinutes(_expirationMinutes);

        var securityKey = new SymmetricSecurityKey(_signingKey);

        var credentials = new SigningCredentials(
            securityKey,
            SecurityAlgorithms.HmacSha256);

        var jwt = new JwtSecurityToken(
            issuer: _issuer,
            audience: _audience,
            claims: claims,
            notBefore: now,
            expires: expiresAt,
            signingCredentials: credentials);

        var token = new JwtSecurityTokenHandler().WriteToken(jwt);

        return (token, expiresAt);
    }
}
