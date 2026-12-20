using AgriSage.Api.Extensions;
using AgriSage.Api.Filters;
using AgriSage.Api.Middleware;
using AgriSage.Application;
using AgriSage.Infrastructure;

var commands = MaintenanceCommands.Detect(args);
var builder = WebApplication.CreateBuilder(MaintenanceCommands.WithoutFlags(args));

if (commands.Count > 0)
{
    MaintenanceCommands.SuppressProviderLogging(builder);
}

// Optional per-developer settings file (gitignored, never published): see appsettings.Local.example.json.
builder.AddLocalSettingsFile();

builder.Services.AddApplication();
// Simulated payments move no money: Development, or a deployed demo server that explicitly allows them.
var simulatedPayments = AgriSage.Infrastructure.Payments.PayOsMode.IsSimulated(builder.Configuration);
AgriSage.Infrastructure.Payments.PayOsMode.EnsureAllowed(simulatedPayments, builder.Environment.IsDevelopment(),
    AgriSage.Infrastructure.Payments.PayOsMode.IsAllowedOutsideDevelopment(builder.Configuration));
// AiService:Mode=Simulated returns made-up predictions: Development only, same rule.
AgriSage.Infrastructure.Ai.AiServiceMode.EnsureAllowed(
    AgriSage.Infrastructure.Ai.AiServiceMode.IsSimulated(builder.Configuration), builder.Environment.IsDevelopment());
// MessageDelivery:SmsProvider=Simulated sends no SMS: Development, or a deployed demo server that allows it on purpose
// (MessageDelivery:AllowSimulatedSmsOutsideDevelopment); the Admin then reads the messages in "Tin nhắn hệ thống".
var simulatedSms = AgriSage.Infrastructure.Messaging.SimulatedSmsMode.IsSimulated(builder.Configuration);
AgriSage.Infrastructure.Messaging.SimulatedSmsMode.EnsureAllowed(simulatedSms, builder.Environment.IsDevelopment(),
    AgriSage.Infrastructure.Messaging.SimulatedSmsMode.IsAllowedOutsideDevelopment(builder.Configuration));
builder.Services.AddInfrastructure(builder.Configuration);
if (builder.Environment.IsEnvironment("Local") && builder.Configuration.GetValue<bool>("LocalFixtures:ReturnStorage"))
    builder.Services.PostConfigure<AgriSage.Infrastructure.Storage.StorageOptions>(options => options.UseLoopbackFixture());
builder.Services.Configure<AgriSage.Application.Features.Diagnosis.AiDiagnosisOptions>(
    options => options.AllowStubResults = builder.Environment.IsDevelopment());

builder.Services.AddControllers(options =>
{
    options.Filters.Add<AgriSage.Api.Authorization.PermissionFilter>();
    options.Filters.Add<ValidationFilter>();
}).AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new UtcDateTimeOffsetConverter()));
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddApiAuthentication();
builder.Services.AddAuthorization();
builder.Services.AddSignalR(options =>
{
    options.MaximumReceiveMessageSize = 4096;
    options.EnableDetailedErrors = false;
});
builder.Services.AddSingleton<Microsoft.AspNetCore.SignalR.IUserIdProvider, AgriSage.Api.Realtime.SubjectUserIdProvider>();
builder.Services.AddScoped<AgriSage.Application.Features.Notifications.IRealtimePublisher, AgriSage.Api.Realtime.SignalRPublisher>();
builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, AgriSage.Api.Authorization.DelegatedPermissionHandler>();
builder.Services.AddApiRateLimiting();
builder.Services.AddApiCors(builder.Configuration);
builder.Services.AddApiSwagger();
// Liveness for a hosting platform (GET /health): the process answers HTTP. It does not touch the database.
builder.Services.AddHealthChecks();

var app = builder.Build();

if (simulatedPayments)
{
    app.Logger.LogWarning(app.Environment.IsDevelopment()
        ? "PayOS:Mode=Simulated - online payments are simulated, no money moves and payOS is not called."
        : "PayOS:Mode=Simulated OUTSIDE Development - online payments are simulated, no money moves and payOS is not called.");
}

if (simulatedSms)
{
    app.Logger.LogWarning(app.Environment.IsDevelopment()
        ? "MessageDelivery:SmsProvider=Simulated - no SMS is sent; codes show at /api/dev/sms-outbox/view and in the Admin page."
        : "MessageDelivery:SmsProvider=Simulated OUTSIDE Development - no SMS is sent; the Admin reads every code in \"Tin nhắn hệ thống\".");
}

if (commands.Count > 0)
{
    Environment.ExitCode = await MaintenanceCommands.RunAsync(app, commands);
    return;
}

// First, so that preflight requests and error responses (401, 422, 500...) carry the CORS headers too.
app.UseCors(CorsExtensions.PolicyName);

app.UseExceptionHandler(_ => { });

if (app.Environment.IsDevelopment())
{
    app.UseApiSwagger();
}

app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapControllers();
app.MapHealthChecks("/health").AllowAnonymous();
app.MapHub<AgriSage.Api.Realtime.EventsHub>("/api/realtime", options => options.CloseOnAuthenticationExpiration = true);

app.Run();
