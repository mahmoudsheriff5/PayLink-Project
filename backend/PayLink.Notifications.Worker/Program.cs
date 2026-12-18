using Microsoft.EntityFrameworkCore;
using PayLink.Shared.Interfaces;
using PayLink.Shared.Messaging;
using PayLink.Notifications.Worker;
using PayLinkApi.Infrastructure;
using PayLinkApi.Modules.Notifications.Options;
using PayLinkApi.Modules.Notifications.Providers;
using PayLinkApi.Modules.Notifications.Services;

var builder = Host.CreateApplicationBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("PayLinkDatabase")
    ?? throw new InvalidOperationException("Connection string 'PayLinkDatabase' is missing.");

builder.Services.AddDbContext<PayLinkDbContext>(options =>
    options.UseMySql(connectionString, new MySqlServerVersion(new Version(8, 0, 0))));

builder.Services.Configure<RabbitMqOptions>(builder.Configuration.GetSection("RabbitMq"));
builder.Services.Configure<NotificationOptions>(builder.Configuration.GetSection("Notifications"));

builder.Services.AddScoped<IAuditLogService, AuditLogService>();
builder.Services.AddScoped<INotificationChannelProvider, MockSmsNotificationProvider>();
builder.Services.AddScoped<INotificationChannelProvider, MockPushNotificationProvider>();
builder.Services.AddScoped<INotificationChannelProvider, MockEmailNotificationProvider>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddHostedService<NotificationsRabbitMqConsumer>();

var host = builder.Build();
await host.RunAsync();
