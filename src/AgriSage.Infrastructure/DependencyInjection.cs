using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Customers;
using AgriSage.Application.Features.GoodsReceipts.Import;
using AgriSage.Application.Features.Auth;
using AgriSage.Application.Features.Auth.Interfaces;
using AgriSage.Application.Features.Notifications;
using AgriSage.Domain.Features.Diagnosis.Entities;
using AgriSage.Infrastructure.Ai;
using AgriSage.Infrastructure.Security;
using AgriSage.Infrastructure.Caching;
using AgriSage.Infrastructure.Authentication;
using AgriSage.Infrastructure.BackgroundJobs;
using AgriSage.Infrastructure.Messaging;
using AgriSage.Infrastructure.Payments;
using AgriSage.Infrastructure.Persistence;
using AgriSage.Infrastructure.Persistence.Interceptors;
using AgriSage.Infrastructure.Persistence.Seed;
using AgriSage.Infrastructure.Services;
using AgriSage.Infrastructure.Spreadsheets;
using AgriSage.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgriSage.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
        services.AddSingleton<AgriSage.Application.Features.Invoices.IInvoicePdfRenderer, AgriSage.Infrastructure.Invoices.InvoicePdfRenderer>();
        services.AddScoped<AgriSage.Application.Features.Invoices.IInvoiceEmailSender, AgriSage.Infrastructure.Invoices.SmtpInvoiceEmailSender>();

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUserService, CurrentUserService>();
        services.AddSingleton<IPasswordHashService, PasswordHashService>();
        services.AddSingleton<IAccessTokenService, AccessTokenService>();
        services.AddSingleton<ISecretTokenService, SecretTokenService>();
        services.AddScoped<IAuthSecurityLock, AuthSecurityLock>();
        services.AddScoped<IAuditRequestMetadata, AuditRequestMetadata>();
        services.AddScoped<INotificationOutboxLock, NotificationOutboxLock>();
        services.AddScoped<IBackgroundJobLock, PostgresBackgroundJobLock>();
        services.AddOptions<AuthSecurityOptions>().Bind(configuration.GetSection("AuthSecurity"))
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<MessageDeliveryOptions>().Bind(configuration.GetSection("MessageDelivery"))
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<SmsDailyBudget>();
        if (SimulatedSmsMode.IsSimulated(configuration))
        {
            // The in-memory outbox the simulated SMS provider writes to (its anonymous page answers only in Development).
            services.AddSingleton<SimulatedSmsOutbox>();
            services.AddSingleton<ISimulatedSmsOutbox>(provider => provider.GetRequiredService<SimulatedSmsOutbox>());
        }
        services.AddSingleton<ISimulatedSmsStore, SimulatedSmsStore>();
        services.AddHttpClient<AuthMessageSender>(client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddTransient<IAuthMessageSender>(provider => provider.GetRequiredService<AuthMessageSender>());
        services.AddTransient<ISmsTextSender>(provider => provider.GetRequiredService<AuthMessageSender>());
        services.AddOptions<BackgroundJobOptions>().Bind(configuration.GetSection("BackgroundJobs"))
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<DatabaseOptions>().Bind(configuration.GetSection(DatabaseOptions.SectionName));
        services.AddOptions<RealtimeOptions>().Bind(configuration.GetSection("Realtime"))
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<RealtimeWakeSignal>();
        services.AddHostedService<PostgresEventListener>();
        services.AddHostedService<RealtimeOutboxWorker>();
        services.AddHostedService<OperationsWorker>();
        services.AddSingleton<IDatabaseErrorClassifier, NpgsqlErrorClassifier>();

        services.AddScoped<SoftDeleteInterceptor>();
        services.AddScoped<AuditableEntityInterceptor>();
        services.AddScoped<ConcurrencyVersionInterceptor>();
        services.AddOptions<RedisOptions>().Bind(configuration.GetSection(RedisOptions.SectionName))
            .Configure(options =>
            {
                if (string.IsNullOrWhiteSpace(options.Url)) options.Url = configuration["REDIS_URL"];
            });
        services.AddSingleton<ICatalogCacheBackend, RedisCatalogCacheBackend>();
        services.AddScoped<ICatalogReadCache, CatalogReadCache>();
        services.AddScoped<CatalogCacheInvalidation>();
        services.AddScoped<CatalogCacheSaveInterceptor>();
        services.AddScoped<CatalogCacheTransactionInterceptor>();

        // Non-secret "Database" settings come from appsettings; only Database:Password is a secret
        // (User Secrets / Database__Password). Nothing connects at startup.
        var connectionString = (configuration.GetSection(DatabaseOptions.SectionName).Get<DatabaseOptions>()
            ?? new DatabaseOptions()).BuildConnectionString();

        services.AddDbContext<AgriSageDbContext>((provider, options) =>
        {
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                options.UseNpgsql();
            }
            else
            {
                options.UseNpgsql(connectionString);
            }

            // Order matters (database design §35.15): soft delete → timestamps → version.
            options.AddInterceptors(
                provider.GetRequiredService<SoftDeleteInterceptor>(),
                provider.GetRequiredService<AuditableEntityInterceptor>(),
                provider.GetRequiredService<ConcurrencyVersionInterceptor>(),
                provider.GetRequiredService<CatalogCacheSaveInterceptor>(),
                provider.GetRequiredService<CatalogCacheTransactionInterceptor>());
        });

        services.AddScoped<IAgriSageDbContext>(provider => provider.GetRequiredService<AgriSageDbContext>());
        services.AddScoped<IRowLockService, RowLockService>();
        services.AddScoped<AgriSage.Application.Features.Permissions.IPermissionWriteLock, PermissionWriteLock>();
        services.AddScoped<ICustomerGroupDefaultSwitcher, CustomerGroupDefaultSwitcher>();
        services.AddScoped<IUserAddressDefaultSwitcher, UserAddressDefaultSwitcher>();

        services.AddOptions<SeedStoreOptions>().Bind(configuration.GetSection(SeedStoreOptions.SectionName));
        services.AddScoped<DatabaseSeeder>();
        services.AddScoped<DebtDemoSeeder>();

        // Object storage (Supabase); nothing connects at startup and a missing configuration fails only on use.
        services.AddOptions<StorageOptions>().Bind(configuration.GetSection(StorageOptions.SectionName));
        services.AddHttpClient<IFileStorageService, SupabaseFileStorageService>(client => client.Timeout = TimeSpan.FromSeconds(30));

        // payOS (F2.4): a missing configuration only makes the payOS endpoints answer 503.
        services.AddOptions<PayOsOptions>().Bind(configuration.GetSection(PayOsOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);
        if (PayOsMode.IsSimulated(configuration))
        {
            // Test environment only (Program refuses this outside Development): no payOS call, the web app gets a test button.
            services.AddSingleton<SimulatedPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(provider => provider.GetRequiredService<SimulatedPaymentGateway>());
            services.AddSingleton<ISimulatedPaymentGateway>(provider => provider.GetRequiredService<SimulatedPaymentGateway>());
        }
        else
        {
            // A named client, not a typed one: the gateway takes a fresh HttpClient for every SDK client it builds.
            services.AddHttpClient(PayOsPaymentGateway.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30));
            services.AddTransient<IPaymentGateway, PayOsPaymentGateway>();
        }

        // Goods receipt Excel template (ClosedXML, stateless).
        services.AddSingleton<AgriSage.Application.Features.Reports.IFinancialWorkbook, FinancialWorkbook>();
        services.AddSingleton<IReceiptSpreadsheet, ClosedXmlReceiptSpreadsheet>();
        services.AddSingleton<AgriSage.Application.Features.Inventory.IPurchaseOrderSpreadsheet, ClosedXmlPurchaseOrderSpreadsheet>();
        services.AddSingleton<AgriSage.Application.Features.Reports.IInventoryReportSpreadsheet, ClosedXmlInventoryReportSpreadsheet>();

        // Objects in the private diagnosis bucket (signed URLs, bytes): the same typed client as the public bucket.
        services.AddTransient<IPrivateFileStore>(provider => (IPrivateFileStore)provider.GetRequiredService<IFileStorageService>());

        // AI inference service (FastAPI). A missing configuration only makes diagnosis cases FAILED, never the API start.
        services.AddOptions<AiServiceOptions>().Bind(configuration.GetSection(AiServiceOptions.SectionName));
        if (AiServiceMode.IsSimulated(configuration))
        {
            // Development only (Program refuses this elsewhere): no call, deterministic made-up predictions.
            services.AddSingleton<SimulatedDiagnosisClient>();
            services.AddScoped<IFixedClassDiagnosisClient>(provider =>
                new FixedClassDiagnosisClient(provider.GetRequiredService<SimulatedDiagnosisClient>()));
        }
        else
        {
            services.AddHttpClient<FastApiDiagnosisClient>(client => client.Timeout = TimeSpan.FromSeconds(130));
            services.AddScoped<IFixedClassDiagnosisClient>(provider =>
                new FixedClassDiagnosisClient(provider.GetRequiredService<FastApiDiagnosisClient>()));
        }

        // General vision models for an ACTIVE model of framework ANTHROPIC (Claude) or GOOGLE (Gemini); the admin enters each
        // provider's key, stored encrypted with SecretEncryption:Key (AI_DIAGNOSIS.md 2.2). Gemini's timeout is set per call
        // from the admin's setting, so the HttpClient's own limit only stops a call that hangs past the largest allowed one.
        services.AddSingleton<ISecretProtector, AesGcmSecretProtector>();
        services.AddScoped<ClaudeDiagnosisClient>();
        services.AddHttpClient<GeminiDiagnosisClient>(client =>
        {
            client.BaseAddress = new Uri(GeminiDiagnosisClient.BaseUrl);
            client.Timeout = TimeSpan.FromSeconds(AiProviderSetting.MaxTimeoutSeconds + 10);
        });
        // The photo check in front of a crop model (D22): Gemini, bounded by GeminiPhotoCheck.MaxTimeoutSeconds per call.
        services.AddHttpClient<GeminiPhotoCheck>(client =>
        {
            client.BaseAddress = new Uri(GeminiDiagnosisClient.BaseUrl);
            client.Timeout = TimeSpan.FromSeconds(GeminiPhotoCheck.MaxTimeoutSeconds + 10);
        });
        services.AddScoped<IAiPhotoCheck>(provider => provider.GetRequiredService<GeminiPhotoCheck>());
        services.AddHttpClient<GeminiConnectionTester>(client =>
        {
            client.BaseAddress = new Uri(GeminiDiagnosisClient.BaseUrl);
            client.Timeout = TimeSpan.FromSeconds(60);
        });
        services.AddScoped<IProviderConnectionTester, AnthropicConnectionTester>();
        services.AddScoped<IProviderConnectionTester>(provider => provider.GetRequiredService<GeminiConnectionTester>());
        services.AddScoped<IAiProviderConnectionTester, AiProviderConnectionTester>();

        // F4.7 seasonal product suggestions: the reminder marks come from SeasonalSuggestions
        // (FLOW_4 "Seasonal product suggestions").
        services.AddOptions<AgriSage.Application.Features.Inventory.SeasonalSuggestionOptions>()
            .Bind(configuration.GetSection(AgriSage.Application.Features.Inventory.SeasonalSuggestionOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddScoped<IAiDiagnosisClient, RoutingDiagnosisClient>();

        return services;
    }
}
