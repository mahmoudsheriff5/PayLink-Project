using Microsoft.EntityFrameworkCore;
using PayLink.Reconciliation.Worker;
using PayLink.Shared.Interfaces;
using PayLink.Shared.Messaging;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.Reconciliation.Services;

var builder = Host.CreateApplicationBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("PayLinkDatabase")
    ?? throw new InvalidOperationException("Connection string 'PayLinkDatabase' is missing.");

builder.Services.AddDbContext<PayLinkDbContext>(options =>
    options.UseMySql(connectionString, new MySqlServerVersion(new Version(8, 0, 0))));

builder.Services.Configure<RabbitMqOptions>(builder.Configuration.GetSection("RabbitMq"));

builder.Services.AddScoped<IAuditLogService, AuditLogService>();
builder.Services.AddScoped<IReconciliationService, ReconciliationService>();
builder.Services.AddHostedService<ReconciliationRabbitMqConsumer>();

var host = builder.Build();
await host.RunAsync();
