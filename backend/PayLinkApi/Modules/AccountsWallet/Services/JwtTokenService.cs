using Microsoft.IdentityModel.Tokens;
using PayLinkApi.Modules.AccountsWallet.Entities;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace PayLinkApi.Modules.AccountsWallet.Services;

// Generates signed JWT access tokens containing customer identity and role claims.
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

    public (string AccessToken, DateTime ExpiresAtUtc) CreateToken(
        User user,
        Customer customer)
    {
        var now = DateTime.UtcNow;
        var expiresAt = now.AddMinutes(_expirationMinutes);

        // Adds the identity, role, and verification level to the token.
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