using Microsoft.EntityFrameworkCore;
using PayLinkApi.Infrastructure;
using PayLink.Shared.Interfaces;
using PayLinkApi.Modules.FraudChecks.Services;
using PayLinkApi.Modules.AccountsWallet.Services;
using PayLinkApi.Modules.BillerCatalog.Services;
using PayLinkApi.Modules.BillerIntegration.Adapters;
using PayLinkApi.Modules.BillerIntegration.Callbacks;
using PayLinkApi.Modules.BillerIntegration.Commands;
using PayLinkApi.Modules.BillerIntegration.Factories;
using PayLinkApi.Modules.BillerIntegration.Options;
using PayLinkApi.Modules.BillerIntegration.Workers;
using Microsoft.AspNetCore.Identity;
using PayLinkApi.Modules.AccountsWallet.Entities;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using PayLinkApi.Modules.FeesCommissions.Services;
using PayLinkApi.Modules.FeesCommissions.Strategies;
using PayLinkApi.Modules.PaymentProcessing.Services;
using PayLinkApi.Modules.PaymentProcessing.States;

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

// Registers fee calculation strategies and the agent commission service.
builder.Services.AddScoped<IFeeCalculationStrategy, FixedFeeStrategy>();
builder.Services.AddScoped<IFeeCalculationStrategy, PercentageFeeStrategy>();
builder.Services.AddScoped<IFeeCalculationStrategy, TieredFeeStrategy>();
builder.Services.AddScoped<IFeeStrategyResolver, FeeStrategyResolver>();
builder.Services.AddScoped<IFeeCalculatorService, FeeCalculatorService>();
builder.Services.AddScoped<IAgentCommissionService, AgentCommissionService>();
builder.Services.AddScoped<IFeeConfigurationService, FeeConfigurationService>();

// Registers the payment lifecycle state machine and each state implementation.
builder.Services.AddScoped<IPaymentState, InitiatedPaymentState>();
builder.Services.AddScoped<IPaymentState, FundsHeldPaymentState>();
builder.Services.AddScoped<IPaymentState, SentToBillerPaymentState>();
builder.Services.AddScoped<IPaymentState, UnknownPaymentState>();
builder.Services.AddScoped<IPaymentState, FailedPaymentState>();
builder.Services.AddScoped<IPaymentState, CompletedPaymentState>();
builder.Services.AddScoped<IPaymentState, RejectedPaymentState>();
builder.Services.AddScoped<IPaymentState, RefundedPaymentState>();
builder.Services.AddScoped<IPaymentStateMachine, PaymentStateMachine>();
builder.Services.AddScoped<IBillInquiryService, BillInquiryService>();
builder.Services.AddScoped<IPaymentOrchestrationService, PaymentOrchestrationService>();
builder.Services.AddScoped<IPaymentQueryService, PaymentQueryService>();
builder.Services.AddScoped<IRefundRequestService, RefundRequestService>();

// Registers customer support blocking and unblocking operations.
builder.Services.AddScoped<ISupportOperationsService, SupportOperationsService>();

// Registers administrator system-limit management operations.
builder.Services.AddScoped<
    IAdminSystemLimitsService,
    AdminSystemLimitsService>();

// Registers Person 3 biller catalog, isolated biller HttpClients, adapters, retry command, and callbacks.
builder.Services.Configure<BillerIntegrationOptions>(builder.Configuration.GetSection("Billers"));
var billerOptions = builder.Configuration.GetSection("Billers").Get<BillerIntegrationOptions>()
    ?? new BillerIntegrationOptions();

builder.Services.AddScoped<IBillerCatalogService, BillerCatalogService>();
builder.Services.AddScoped<IBillerCatalog>(sp => sp.GetRequiredService<IBillerCatalogService>());
builder.Services.AddScoped<IServiceBillerLookup>(sp => sp.GetRequiredService<IBillerCatalogService>());

builder.Services.AddHttpClient(ElectroCoAdapter.Code, client =>
{
    if (Uri.TryCreate(billerOptions.ElectroCo.BaseUrl, UriKind.Absolute, out var uri))
        client.BaseAddress = uri;
    client.Timeout = TimeSpan.FromSeconds(billerOptions.ElectroCo.TimeoutSeconds > 0 ? billerOptions.ElectroCo.TimeoutSeconds : 10);
});
builder.Services.AddHttpClient(AquaCoAdapter.Code, client =>
{
    if (Uri.TryCreate(billerOptions.AquaCo.BaseUrl, UriKind.Absolute, out var uri))
        client.BaseAddress = uri;
    client.Timeout = TimeSpan.FromSeconds(billerOptions.AquaCo.TimeoutSeconds > 0 ? billerOptions.AquaCo.TimeoutSeconds : 10);
});
builder.Services.AddHttpClient(TopUpNetAdapter.Code, client =>
{
    if (Uri.TryCreate(billerOptions.TopUpNet.BaseUrl, UriKind.Absolute, out var uri))
        client.BaseAddress = uri;
    client.Timeout = TimeSpan.FromSeconds(billerOptions.TopUpNet.TimeoutSeconds > 0 ? billerOptions.TopUpNet.TimeoutSeconds : 10);
});

builder.Services.AddScoped<INamedBillerAdapter, ElectroCoAdapter>();
builder.Services.AddScoped<INamedBillerAdapter, AquaCoAdapter>();
builder.Services.AddScoped<INamedBillerAdapter, TopUpNetAdapter>();
builder.Services.AddScoped<IBillerAdapterFactory, BillerAdapterFactory>();
builder.Services.AddScoped<IUnknownPaymentStatusCommand, QueryPaymentStatusCommand>();
builder.Services.AddScoped<ITopUpNetCallbackService, TopUpNetCallbackService>();
builder.Services.AddHostedService<UnknownPaymentRetryWorker>();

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
