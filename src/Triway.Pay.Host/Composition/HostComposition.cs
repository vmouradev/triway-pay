using Npgsql;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Triway.Pay.Api;
using Triway.Pay.Modules.Reconciliation.Adapters;
using Triway.Pay.Modules.Reconciliation.Application;
using Triway.Pay.Modules.Audit;
using Triway.Pay.Modules.Audit.Application;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.LocalPsp;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Ledger.Application;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.Modules.Payments.Ingest.Kafka;
using Triway.Pay.Modules.Payments.Ingest.Nats;
using Triway.Pay.Modules.Payments.Persistence;
using Triway.Pay.SharedKernel;
using Triway.Pay.SharedKernel.Messaging;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;
using Triway.Pay.Modules.Webhooks.Http;
using Triway.Pay.Modules.Ai.OpenAi;
using Triway.Pay.Modules.Webhooks.Vault;

namespace Triway.Pay.Host;

internal sealed class HostConfigurationException(string message) : InvalidOperationException(message);

internal static class HostComposition
{
    private static DbContextOptions<PaymentsDbContext> Database(IConfiguration configuration)
    {
        var connection = configuration.GetConnectionString("Payments");
        if (string.IsNullOrWhiteSpace(connection))
            throw new HostConfigurationException("Defina ConnectionStrings:Payments para o PostgreSQL.");

        try
        {
            // Valida a sintaxe no boot: sem isso o erro só aparece na primeira conexão (ex.: /health/ready).
            _ = new NpgsqlConnectionStringBuilder(connection);
        }
        catch (ArgumentException)
        {
            // Não repete o valor: a connection string pode conter a senha.
            throw new HostConfigurationException("ConnectionStrings:Payments não é uma connection string válida do PostgreSQL.");
        }

        return new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(connection, postgres => postgres.SetPostgresVersion(17, 0)).Options;
    }

    /// <summary>"migrate" só vale sozinho: misturado com outros argumentos é erro, nunca sobe o servidor.</summary>
    public static bool IsMigrateCommand(string[] args)
    {
        if (!args.Contains("migrate", StringComparer.Ordinal))
            return false;
        if (args.Length != 1)
            throw new HostConfigurationException("O comando migrate não aceita outros argumentos.");
        return true;
    }

    public static async Task MigrateAsync(IConfiguration configuration)
    {
        await using var db = new PaymentsDbContext(Database(configuration));
        await PaymentsDatabaseMigrator.MigrateAsync(db);
    }

    internal static int Positive(IConfiguration configuration, string key, int fallback, int max = int.MaxValue)
    {
        if (configuration[key] is not { } value)
            return fallback;
        if (!int.TryParse(value, out var number) || number < 1 || number > max)
            throw new HostConfigurationException($"Defina {key} entre 1 e {max}.");
        return number;
    }

    internal static DispatchSettings Settings(IConfiguration configuration, string section,
        int defaultIntervalSeconds = 5, int maxBatchSize = int.MaxValue)
    {
        const int maxDelaySeconds = (int)((uint.MaxValue - 1) / 1000);
        var interval = Positive(configuration, $"{section}:IntervalSeconds", defaultIntervalSeconds, maxDelaySeconds);
        var batch = Positive(configuration, $"{section}:BatchSize", 20, maxBatchSize);
        return new DispatchSettings(TimeSpan.FromSeconds(interval), batch);
    }

    internal static void AddCredentialLimits(WebApplicationBuilder builder)
    {
        var max = CredentialLimits.Default;
        if (builder.Configuration["Credentials:MaxActivePerTenant"] is { } value &&
            (!int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out max) ||
             max is < 1 or > 1000))
            throw new HostConfigurationException("Defina Credentials:MaxActivePerTenant entre 1 e 1000.");
        builder.Services.AddSingleton(new CredentialLimits(max));
    }

    internal static void AddWebhooks(WebApplicationBuilder builder, RolePlan? plan = null)
    {
        plan ??= RolePlan.All;
        var settings = Settings(builder.Configuration, "WebhookDelivery");
        var services = builder.Services;
        if (builder.Environment.IsDevelopment() && builder.Configuration["Psp:Mode"] is "Fake" or "Http")
        {
            AddWebhookSecrets(services, builder.Configuration, builder.Environment,
                LabKeyMaterial.Read(builder.Configuration, plan));
        }
        else
        {
            services.AddSingleton<IWebhookKeyringProvider, DisabledWebhookKeyringProvider>();
        }
        services.AddSingleton<IIntegrationEventSchema, WebhookEndpointDisabled>();
        services.AddSingleton<IntegrationEventCatalog>();
        services.AddSingleton<IWebhookEndpointStore, WebhookEndpointStore>();
        services.AddSingleton<IWebhookDeliveryStore, WebhookDeliveryStore>();
        services.AddSingleton<IDeliveryManagementStore, DeliveryManagementStore>();
        services.AddSingleton<IDeliveryManagement, DeliveryManagement>();
        services.AddSingleton<IWebhookAdministration, WebhookAdministration>();
        services.AddSingleton<IDnsResolver, SystemDnsResolver>();
        services.AddSingleton(sp => new DestinationPolicy(sp.GetRequiredService<IDnsResolver>()));
        services.AddSingleton<IWebhookTransport, HttpWebhookTransport>();
        services.AddSingleton(new WebhookRetryPolicy(Random.Shared.NextDouble));
        services.AddSingleton<WebhookDeliveryProcessor>();
        if (plan.IsWorker)
            services.AddHostedService(sp => new WebhookDeliveryService(sp.GetRequiredService<ITenantDirectory>(),
                sp.GetRequiredService<WebhookDeliveryProcessor>(), settings, sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<IOperationalLog>()));
    }

    // Formato canonico "D" de 36 caracteres, sem espacos: qualquer variacao deixa as rotas ops fechadas (ADR-012).
    // O .NET apara espacos no parse, por isso o tamanho exato e conferido antes.
    private static bool TryParseCanonicalGuid(string? value, out Guid guid)
    {
        guid = Guid.Empty;
        return value is { Length: 36 } && Guid.TryParseExact(value, "D", out guid);
    }

    private static void AddWebhookSecrets(IServiceCollection services, IConfiguration configuration,
        IHostEnvironment environment, LabKeyMaterial? keys)
    {
        var address = configuration["Webhooks:Vault:Address"];
        var keyName = configuration["Webhooks:Vault:KeyName"];
        if (address is null && keyName is null)
        {
            services.AddSingleton<IKeyEncryptionKey>(_ => keys is null
                ? new DevelopmentKeyEncryptionKey(environment.EnvironmentName)
                : new DevelopmentKeyEncryptionKey(environment.EnvironmentName, keys.KeyEncryptionKey,
                    keys.KeyEncryptionKeyId));
        }
        else
        {
            try
            {
                var options = new VaultTransitOptions(address ?? "", keyName ?? "",
                    Environment.GetEnvironmentVariable("VAULT_TOKEN") ?? "", environment.EnvironmentName);
                services.AddSingleton<IKeyEncryptionKey>(_ => new VaultTransitKeyEncryptionKey(options));
            }
            catch (ArgumentException)
            {
                throw new HostConfigurationException("Verifique Webhooks:Vault:Address, Webhooks:Vault:KeyName e VAULT_TOKEN.");
            }
        }
        services.AddSingleton<WebhookSecretCipher>();
        services.AddSingleton<IWebhookSecretStore, WebhookSecretStore>();
        services.AddSingleton<IWebhookKeyringProvider, SecretStoreKeyringProvider>();
    }

    internal static void AddAi(WebApplicationBuilder builder)
    {
        var section = builder.Configuration.GetSection("Ai:OpenAi");
        if (!section.GetChildren().Any())
            return;
        try
        {
            var timeout = section["TimeoutSeconds"] is { } seconds ? TimeSpan.FromSeconds(int.Parse(seconds)) : (TimeSpan?)null;
            builder.Services.AddSingleton(new OpenAiCompatibleOptions(section["BaseUrl"], section["Model"] ?? "",
                Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? "", timeout));
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException)
        {
            throw new HostConfigurationException("Verifique Ai:OpenAi:BaseUrl, Model, TimeoutSeconds e OPENAI_API_KEY.");
        }
    }

    internal static void AddOutboxRelay(WebApplicationBuilder builder, RolePlan? plan = null)
    {
        plan ??= RolePlan.All;
        var settings = Settings(builder.Configuration, "OutboxRelay");
        var types = builder.Configuration.GetSection("Webhooks:PublicEventTypes").Get<string[]>()
            ?? ["PaymentCaptured", "RefundConfirmed", WebhookEndpointDisabled.EventType];
        var services = builder.Services;
        try
        {
            _ = WebhookEndpoint.ValidateTypes(types);
        }
        catch (ArgumentException)
        {
            throw new HostConfigurationException("Webhooks:PublicEventTypes inválido (1 a 20 identificadores simples).");
        }

        if (builder.Environment.IsDevelopment() && builder.Configuration["Psp:Mode"] is "Fake" or "Http")
        {
            if (LabKeyMaterial.Read(builder.Configuration, plan) is { } keys)
                services.AddSingleton<IAuditCommitmentKey>(new DevelopmentCommitmentKey(keys.AuditKey));
            else
                services.AddSingleton<IAuditCommitmentKey, DevelopmentCommitmentKey>();
            services.AddSingleton<IAuditLogStore, PostgresAuditLogStore>();
            services.AddSingleton(sp => new GetAuditProof(sp.GetRequiredService<IAuditLogStore>(),
                sp.GetRequiredService<IAuditCommitmentKey>(), "triway-dev"));
            services.AddSingleton<IEventHandler>(sp => new AuditIngestion(sp.GetRequiredService<IAuditLogStore>(),
                sp.GetRequiredService<IAuditCommitmentKey>(), sp.GetRequiredService<IntegrationEventCatalog>(), "triway-dev"));
        }

        services.AddSingleton<IEventHandler>(sp => new WebhookFanOutHandler(
            sp.GetRequiredService<IWebhookEndpointStore>(), sp.GetRequiredService<IWebhookDeliveryStore>(),
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<IOperationalLog>(), types));
        services.AddSingleton<IEventPublisher, InProcessEventPublisher>();
        services.AddSingleton<OutboxRelay>();
        if (plan.IsWorker)
            services.AddHostedService(sp => new OutboxRelayService(sp.GetRequiredService<ITenantDirectory>(),
                sp.GetRequiredService<OutboxRelay>(), settings, sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<IOperationalLog>()));
    }

    private const string Ready = "ready";

    // Só o código de status: o corpo nunca descreve o motivo da falha (anônimo) e as páginas de status não o preenchem.
    private static Task NoBody(HttpContext context, HealthReport report)
    {
        if (context.Features.Get<IStatusCodePagesFeature>() is { } pages)
            pages.Enabled = false;
        return Task.CompletedTask;
    }

    private static bool JournalMode(IConfiguration configuration) => configuration["PaymentIngest:Journal:Mode"] switch
    {
        null or "Spill" => false,
        "Primary" => true,
        _ => throw new HostConfigurationException("Defina PaymentIngest:Journal:Mode como Spill ou Primary.")
    };

    public static WebApplication Build(WebApplicationBuilder builder) =>
        Build(builder, (services, configuration) => configuration["PaymentIngest:Journal:Provider"] switch
        {
            null or "Nats" => services.AddNatsPaymentIngestJournal(configuration),
            "Kafka" => services.AddKafkaPaymentIngestJournal(configuration),
            _ => throw new HostConfigurationException("Defina PaymentIngest:Journal:Provider como Nats ou Kafka.")
        });

    internal static WebApplication Build(WebApplicationBuilder builder,
        Func<IServiceCollection, IConfiguration, IServiceCollection> addJournal)
    {
        var configuration = builder.Configuration;
        ProductionGuard.Enforce(builder.Environment, configuration);
        var plan = RolePlan.Read(configuration);
        _ = LabKeyMaterial.Read(configuration, plan);
        var hosting = HostingOptions.Read(configuration);
        AppComposition.AddServices(builder, plan.IsApi);
        CheckoutComposition.AddServices(builder);
        var options = Database(configuration);
        if (!builder.Environment.IsDevelopment() || configuration["Psp:Mode"] is not ("Fake" or "Http"))
            throw new HostConfigurationException("PSP indisponível. Psp:Mode exige Fake ou Http em Development.");

        var refund = Settings(configuration, "RefundDispatch");
        var services = builder.Services;
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);
        services.Configure<HostOptions>(host => host.ShutdownTimeout = hosting.Shutdown);
        builder.Logging.AddFilter("Microsoft", LogLevel.None);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddTriwayPayApi();
        AddCredentialLimits(builder);
        services.AddSingleton(options);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IOperationalLog, OperationalLogger>();
        services.AddSingleton<IApiCredentialStore, ApiCredentialStore>();
        services.AddSingleton<ITransientFailureDetector, PostgresTransientFailureDetector>();
        services.AddSingleton<ApiClientIssuer>();
        if (TryParseCanonicalGuid(configuration["Operations:PlatformTenantId"], out var platform) && platform != Guid.Empty)
        {
            services.AddSingleton(new PlatformTenant(platform));
            services.AddSingleton<IOutboxOperationsStore, OutboxOperationsStore>();
            services.AddSingleton<IOutboxOperations, OutboxOperations>();
        }
        services.AddSingleton<ITenantDirectory, PostgresTenantDirectory>();
        if (configuration["Psp:Mode"] == "Http")
            HttpPspAccount.Register(services, configuration);
        else
            DevelopmentAccounts.Register(services, configuration, plan.IsWorker);
        var secret = configuration["Webhook:Secret"];
        var isLocalWebhook = configuration["Psp:Provider"] == "LocalPsp" && configuration.GetValue<bool>("App:LocalDev")
            && !string.IsNullOrWhiteSpace(secret);
        if (isLocalWebhook)
        {
            try
            {
                services.AddSingleton(new LocalWebhookVerifier(secret!));
            }
            catch (ArgumentException exception)
            {
                throw new HostConfigurationException(exception.Message);
            }
        }
        var isLocalCheckout = plan.IsApi && configuration["Psp:Provider"] == "LocalPsp"
            && configuration.GetValue<bool>("Checkout:Enabled");
        if (isLocalCheckout)
            services.AddSingleton<ICheckoutSimulator>(sp => new CheckoutSimulator(
                sp.GetRequiredKeyedService<HttpClient>("LocalPsp"), configuration["Psp:LocalPsp:Token"]!,
                sp.GetRequiredService<IProviderUpdateHandler>()));
        if (isLocalCheckout || isLocalWebhook)
        {
            services.AddSingleton<IProviderEventStore, ProviderEventStore>();
            services.AddSingleton<IProviderUpdateHandler, ProviderUpdateHandler>();
        }

        var retention = TimeSpan.FromDays(1);
        var age = TimeSpan.FromMinutes(1);
        var policy = new PaymentPolicy(Money.Create(10_000, "BRL"));
        const string enabledKey = "PaymentIngest:Journal:Enabled";
        var isJournalEnabled = false;
        if (configuration[enabledKey] is { } enabled && !bool.TryParse(enabled, out isJournalEnabled))
            throw new HostConfigurationException($"Defina {enabledKey} como true ou false.");

        services.AddSingleton(sp => new PaymentIdempotencyService(options, policy,
            sp.GetRequiredService<TimeProvider>(), retention, isJournalEnabled));
        Func<IServiceProvider, IPaymentCreator> creator = sp => sp.GetRequiredService<PaymentIdempotencyService>();
        if (!string.IsNullOrEmpty(configuration["PaymentIngest:Writers"]))
        {
            var writers = Positive(configuration, "PaymentIngest:Writers", 1, 16);
            var maxBatch = Positive(configuration, "PaymentIngest:MaxBatchSize", 100, 500);
            BatchingPaymentCreator Batch(IServiceProvider sp) =>
                new(sp.GetRequiredService<PaymentIdempotencyService>(), writers, maxBatch);
            if (isJournalEnabled)
            {
                services.AddSingleton<BatchingPaymentCreator>(Batch);
                creator = sp => sp.GetRequiredService<BatchingPaymentCreator>();
            }
            else
                creator = Batch;
        }
        if (isJournalEnabled)
        {
            var interval = TimeSpan.FromSeconds(Positive(configuration, "PaymentIngest:Journal:BreakerSeconds", 2, 60));
            var isPrimary = JournalMode(configuration);
            if (isPrimary)
                services.AddSingleton(new PendingPaymentHint(2));
            var drainers = Positive(configuration, "PaymentIngest:Journal:Drainers", 1, 32);
            var drainBatch = Positive(configuration, "PaymentIngest:Journal:DrainBatchSize", 100, 1000);
            addJournal(services, configuration);
            services.AddSingleton<IIngestRejectionStore, IngestRejectionStore>();
            services.AddSingleton<IPaymentCreator>(sp => new SpillingPaymentCreator(creator(sp),
                sp.GetRequiredService<IPaymentIngestJournal>(), sp.GetRequiredService<ITransientFailureDetector>(),
                sp.GetRequiredService<TimeProvider>(), interval, isPrimary, policy));
            if (plan.IsWorker)
                for (var drainer = 0; drainer < drainers; drainer++)
                    services.AddSingleton<IHostedService>(sp => new PaymentIngestDrainService(
                        sp.GetRequiredService<IPaymentIngestJournal>(),
                        sp.GetRequiredService<PaymentIdempotencyService>().CreateBatchAsync,
                        sp.GetRequiredService<ITransientFailureDetector>(), sp.GetRequiredService<TimeProvider>(),
                        sp.GetRequiredService<IOperationalLog>(), drainBatch,
                        sp.GetRequiredService<IIngestRejectionStore>()));
        }
        else
            services.AddSingleton(creator);
        services.AddSingleton<IStatementReader, SyntheticCsvReader>();
        services.AddSingleton<IReconciliationStore, PostgresReconciliationStore>();
        services.AddSingleton<IReconciliationCandidateSource, PostgresReconciliationCandidateSource>();
        services.AddSingleton<ImportStatement>();
        services.AddSingleton<ListReviewCases>();
        services.AddSingleton<ExportReviewCases>();
        try
        {
            services.AddSingleton(AdjustmentLimit.Parse(configuration["Reconciliation:Adjustment:MaxMinor"]));
        }
        catch (AdjustmentConfigurationException exception)
        {
            throw new HostConfigurationException(exception.Message);
        }
        services.AddSingleton<DecideReviewCase>();
        services.AddSingleton<ILedgerReadStore, PostgresLedgerReadStore>();
        services.AddSingleton<ILedgerReader, LedgerReader>();
        services.AddSingleton<IPaymentListStore, PaymentListStore>();
        services.AddSingleton<IPaymentLister, PaymentLister>();
        services.AddSingleton<IPaymentOverviewStore, PaymentOverviewStore>();
        services.AddSingleton<IPaymentOverviewReader, PaymentOverviewReader>();
        var readCache = CachedPaymentReader.ReadTtl(configuration);
        services.AddSingleton<IPaymentReader>(sp => readCache is { } ttl
            ? new CachedPaymentReader(sp.GetRequiredService<PaymentIdempotencyService>(), ttl, sp.GetRequiredService<TimeProvider>())
            : sp.GetRequiredService<PaymentIdempotencyService>());
        services.AddSingleton<IPaymentAttemptStore, PaymentAttemptStore>();
        services.AddSingleton(sp => new PaymentAttemptProcessor(sp.GetRequiredService<IPaymentAttemptStore>(),
            sp.GetRequiredService<IPaymentAccountResolver>(), sp.GetRequiredService<TimeProvider>(),
            age, 50, sp.GetRequiredService<IOperationalLog>()));

        services.AddSingleton(sp => new RefundStore(options, sp.GetRequiredService<TimeProvider>(), retention));
        services.AddSingleton<IRefundStore>(sp => sp.GetRequiredService<RefundStore>());
        services.AddSingleton<IRefundRequester>(sp => sp.GetRequiredService<RefundStore>());
        services.AddSingleton<IRefundReader>(sp => sp.GetRequiredService<RefundStore>());
        services.AddSingleton(sp => new RefundProcessor(sp.GetRequiredService<IRefundStore>(),
            sp.GetRequiredService<IPaymentAccountResolver>(), sp.GetRequiredService<TimeProvider>(),
            age, refund.BatchSize, sp.GetRequiredService<IOperationalLog>()));
        services.AddSingleton<RefundDispatcher>();
        services.AddSingleton(sp => new RefundDispatchCycle(sp.GetRequiredService<ITenantDirectory>(),
            sp.GetRequiredService<RefundDispatcher>().DispatchAsync, sp.GetRequiredService<IOperationalLog>()));
        services.AddSingleton(refund);
        if (plan.IsWorker)
            services.AddHostedService<RefundDispatchService>();
        AddWebhooks(builder, plan);
        AddOutboxRelay(builder, plan);
        AddAi(builder);
        var isIngestOnly = plan is { IsApi: true, IsWorker: false } &&
            bool.TryParse(configuration["PaymentIngest:Journal:Enabled"], out var journalOn) && journalOn && JournalMode(configuration);
        services.AddHealthChecks().AddCheck("database", isIngestOnly
            ? new IngestOnlyReadinessCheck()
            : new CachedHealthCheck(new DatabaseReadinessCheck(options), hosting.ReadinessCache, TimeProvider.System), tags: [Ready]);

        var app = builder.Build();
        hosting.UseForwardedHeaders(app);
        hosting.UseHsts(app);
        AppComposition.UseSecurityHeaders(app);
        if (plan.IsApi)
        {
            app.MapTriwayPayApi();
            if (app.Services.GetService<LocalWebhookVerifier>() is not null)
                app.MapPost("/v1/psp/webhooks/localpsp", LocalWebhookEndpoint.ReceiveAsync);
            CheckoutComposition.Map(app);
            AppComposition.Map(app);
        }
        // Sondas no roteamento, antes de o esquema Bearer padrão consultar credenciais (ADR-028, ADR-032).
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false, ResponseWriter = NoBody })
            .AllowAnonymous().ShortCircuit();
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains(Ready), ResponseWriter = NoBody })
            .AllowAnonymous().ShortCircuit();
        return app;
    }
}
