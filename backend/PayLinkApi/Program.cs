using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLink.Shared.Interfaces;
using PayLinkApi.Modules.FraudChecks.Services;
using PayLinkApi.Modules.AccountsWallet.Services;
using Microsoft.AspNetCore.Identity;
using PayLinkApi.Modules.AccountsWallet.Entities;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);
// Reads the signing key and validation settings used by JWT authentication.
var jwtSecret = builder.Configuration["Jwt:Secret"]
    ?? throw new InvalidOperationException("JWT secret is missing.");

var jwtKey = Convert.FromBase64String(jwtSecret);

if (jwtKey.Length < 32)
    throw new InvalidOperationException("JWT secret must contain at least 32 bytes.");

var jwtIssuer = builder.Configuration["Jwt:Issuer"]
    ?? throw new InvalidOperationException("JWT issuer is missing.");

var jwtAudience = builder.Configuration["Jwt:Audience"]
    ?? throw new InvalidOperationException("JWT audience is missing.");

// Configures ASP.NET Core to validate incoming JWT tokens.
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtIssuer,

            ValidateAudience = true,
            ValidAudience = jwtAudience,

            ValidateLifetime = true,

            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(jwtKey),

            ClockSkew = TimeSpan.FromSeconds(30),

            NameClaimType = "name",
            RoleClaimType = "role"
        };
    });

builder.Services.AddAuthorization();

// Registers the fraud-check service used before payment processing.
builder.Services.AddScoped<IFraudCheckService, FraudCheckService>();

// Registers PayLinkDbContext and configures it to connect to MySQL.
var connectionString = builder.Configuration
    .GetConnectionString("PayLinkDatabase")
    ?? throw new InvalidOperationException("Database connection string is missing.");

builder.Services.AddDbContext<PayLinkDbContext>(options =>
    options.UseMySql(
        connectionString,
        new MySqlServerVersion(new Version(8, 0, 0))
    )
);
// Registers the JWT generator and authentication services.
builder.Services.AddScoped<IJwtTokenService, JwtTokenService>();
// Registers the password hashing and customer registration services.
builder.Services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddScoped<IAuthService, AuthService>();

// Registers the shared audit logging service.
builder.Services.AddScoped<IAuditLogService, AuditLogService>();
// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

builder.Services.AddScoped<
    ICustomerVerificationService,
    CustomerVerificationService>();

// Registers the wallet and top-up services for dependency injection.
builder.Services.AddScoped<IWalletService, WalletService>();
builder.Services.AddScoped<IWalletTopUpService, WalletTopUpService>();

// Registers customer support blocking and unblocking operations.
builder.Services.AddScoped<ISupportOperationsService, SupportOperationsService>();

// Registers administrator system-limit management operations.
builder.Services.AddScoped<
    IAdminSystemLimitsService,
    AdminSystemLimitsService>();

builder.Services.AddControllers();

var app = builder.Build();  
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

await PayLinkDbSeeder.SeedAsync(
    app.Services,
    includeDemoAccounts: app.Environment.IsDevelopment());

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

var summaries = new[]
{
    "Freezing", "Bracing", "Chilly", "Cool", "Mild", "Warm", "Balmy", "Hot", "Sweltering", "Scorching"
};

app.MapGet("/weatherforecast", () =>
{
    var forecast = Enumerable.Range(1, 5).Select(index =>
        new WeatherForecast
        (
            DateOnly.FromDateTime(DateTime.Now.AddDays(index)),
            Random.Shared.Next(-20, 55),
            summaries[Random.Shared.Next(summaries.Length)]
        ))
        .ToArray();
    return forecast;
})
.WithName("GetWeatherForecast");

app.Run();

record WeatherForecast(DateOnly Date, int TemperatureC, string? Summary)
{
    public int TemperatureF => 32 + (int)(TemperatureC / 0.5556);
}
