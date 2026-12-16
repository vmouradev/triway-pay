using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;
using Triway.Pay.Modules.Webhooks.Http;
using Triway.Pay.Modules.Ai.OpenAi;
using Triway.Pay.Modules.Webhooks.Vault;
using Triway.Pay.Api;
using Triway.Pay.SharedKernel;
using Triway.Pay.Host;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Persistence;

namespace Triway.Pay.EndToEnd.Tests;

[CollectionDefinition("Host environment", DisableParallelization = true)]
public sealed class HostEnvironmentCollection;

[Collection("Host environment")]
public sealed class HostTests
{
    private const string Offline = "Host=127.0.0.1;Port=1;Database=offline;Timeout=1";

    internal static WebApplication Build(string? connection, string environment = "Development", string? mode = "Fake",
        string interval = "1", ICredentialAuthenticator? authenticator = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        if (authenticator is not null)
            builder.Services.AddSingleton(authenticator);
        builder.Configuration["ConnectionStrings:Payments"] = connection;
        builder.Configuration["Psp:Mode"] = mode;
        builder.Configuration["RefundDispatch:IntervalSeconds"] = interval;
        return HostComposition.Build(builder);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("10000001")]
    [InlineData("abc")]
    [InlineData("-5")]
    [InlineData("")]
    public void InvalidAdjustmentLimitFailsAtStartupWithAClearMessage(string value)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Configuration["ConnectionStrings:Payments"] = Offline;
        builder.Configuration["Psp:Mode"] = "Fake";
        builder.Configuration["Reconciliation:Adjustment:MaxMinor"] = value;
        var error = Assert.Throws<HostConfigurationException>(() => HostComposition.Build(builder));
        Assert.Contains("Reconciliation:Adjustment:MaxMinor", error.Message);
    }

    [Fact]
    public void InvalidVaultConfigurationFailsAtStartupWithoutEcho()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Configuration["ConnectionStrings:Payments"] = Offline;
        builder.Configuration["Psp:Mode"] = "Fake";
        var marker = Guid.NewGuid().ToString("N");
        builder.Configuration["Webhooks:Vault:Address"] = $"http://{marker}@example.org/";
        builder.Configuration["Webhooks:Vault:KeyName"] = "webhooks";
        var error = Assert.Throws<HostConfigurationException>(() => HostComposition.Build(builder));
        Assert.Contains("Vault", error.Message);
        Assert.DoesNotContain(marker, error.ToString());
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task AiSettingsAreOptionalAndTheKeyComesOnlyFromTheEnvironment()
    {
        var original = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        var key = Guid.NewGuid().ToString("N");
        WebApplicationBuilder Builder()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
            builder.Configuration["ConnectionStrings:Payments"] = Offline;
            builder.Configuration["Psp:Mode"] = "Fake";
            return builder;
        }
        try
        {
            Environment.SetEnvironmentVariable("OPENAI_API_KEY", null);
            await using (var without = HostComposition.Build(Builder()))
                Assert.Null(without.Services.GetService<OpenAiCompatibleOptions>());

            var missingKey = Builder();
            missingKey.Configuration["Ai:OpenAi:Model"] = "modelo-x";
            var noKey = Assert.Throws<HostConfigurationException>(() => HostComposition.Build(missingKey));
            Assert.Contains("OPENAI_API_KEY", noKey.Message);

            Environment.SetEnvironmentVariable("OPENAI_API_KEY", key);
            var bad = Builder();
            bad.Configuration["Ai:OpenAi:Model"] = "modelo-x";
            bad.Configuration["Ai:OpenAi:BaseUrl"] = $"http://{key}.example.org/v1";
            var error = Assert.Throws<HostConfigurationException>(() => HostComposition.Build(bad));
            Assert.DoesNotContain(key, error.ToString());
            Assert.Null(error.InnerException);

            var good = Builder();
            good.Configuration["Ai:OpenAi:Model"] = "modelo-x";
            good.Configuration["Ai:OpenAi:BaseUrl"] = "http://localhost:20128/v1";
            good.Configuration["Ai:OpenAi:TimeoutSeconds"] = "45";
            await using var app = HostComposition.Build(good);
            var options = app.Services.GetRequiredService<OpenAiCompatibleOptions>();
            Assert.Equal("http://localhost:20128/v1/", options.BaseUrl.AbsoluteUri);
            Assert.Equal(TimeSpan.FromSeconds(45), options.Timeout);
            Assert.DoesNotContain(key, options.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("OPENAI_API_KEY", original);
        }
    }

    [Fact]
    public async Task VaultRequiresEnvironmentTokenAndNeverEchoesIt()
    {
        var original = Environment.GetEnvironmentVariable("VAULT_TOKEN");
        var token = Guid.NewGuid().ToString("N");
        WebApplicationBuilder Builder()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
            builder.Configuration["ConnectionStrings:Payments"] = Offline;
            builder.Configuration["Psp:Mode"] = "Fake";
            builder.Configuration["Webhooks:Vault:Address"] = "http://127.0.0.1:8200";
            builder.Configuration["Webhooks:Vault:KeyName"] = "hooks";
            builder.Configuration["VAULT_TOKEN"] = token;
            return builder;
        }
        try
        {
            Environment.SetEnvironmentVariable("VAULT_TOKEN", null);
            Assert.Throws<HostConfigurationException>(() => HostComposition.Build(Builder()));
            Environment.SetEnvironmentVariable("VAULT_TOKEN", token);
            var partial = Builder();
            partial.Configuration["Webhooks:Vault:KeyName"] = null;
            var error = Assert.Throws<HostConfigurationException>(() => HostComposition.Build(partial));
            Assert.DoesNotContain(token, error.ToString());
            await using var app = HostComposition.Build(Builder());
            Assert.IsType<VaultTransitKeyEncryptionKey>(app.Services.GetRequiredService<IKeyEncryptionKey>());
        }
        finally
        {
            Environment.SetEnvironmentVariable("VAULT_TOKEN", original);
        }
    }

    [Fact]
    public async Task RegistersWebhookWorkerAndAdapters()
    {
        await using var app = Build(Offline);
        Assert.Contains(app.Services.GetServices<IHostedService>(), s => s is WebhookDeliveryService);
        Assert.IsType<WebhookDeliveryStore>(app.Services.GetRequiredService<IWebhookDeliveryStore>());
        Assert.IsType<HttpWebhookTransport>(app.Services.GetRequiredService<IWebhookTransport>());
    }

    [Fact]
    public async Task DevelopmentKeyIsStableOnlyWithinOneHost()
    {
        await using var first = Build(Offline);
        await using var second = Build(Offline);
        var kek = first.Services.GetRequiredService<IKeyEncryptionKey>();
        Assert.IsType<DevelopmentKeyEncryptionKey>(kek);
        var other = second.Services.GetRequiredService<IKeyEncryptionKey>();
        var dek = new byte[32];
        var wrapped = await kek.WrapAsync(dek, "test");
        Assert.Equal(dek, await first.Services.GetRequiredService<IKeyEncryptionKey>()
            .UnwrapAsync(wrapped.KekId, wrapped.Bytes, "test"));
        await Assert.ThrowsAsync<WebhookSecretException>(() => other.UnwrapAsync(wrapped.KekId, wrapped.Bytes, "test"));
    }

    [Theory]
    [InlineData("IntervalSeconds", "0")]
    [InlineData("IntervalSeconds", "4294968")]
    [InlineData("BatchSize", "-1")]
    [InlineData("BatchSize", "invalid")]
    public void RejectsInvalidWebhookSettings(string name, string value)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration[$"WebhookDelivery:{name}"] = value;
        Assert.Contains(name, Assert.Throws<HostConfigurationException>(() => HostComposition.AddWebhooks(builder)).Message);
    }

    [Theory]
    [InlineData(null, 20)]
    [InlineData("1", 1)]
    [InlineData("1000", 1000)]
    public void ReadsTheActiveCredentialLimit(string? value, int expected)
    {
        var builder = WebApplication.CreateBuilder();
        if (value != null)
            builder.Configuration["Credentials:MaxActivePerTenant"] = value;
        HostComposition.AddCredentialLimits(builder);
        using var services = builder.Services.BuildServiceProvider();
        Assert.Equal(expected, services.GetRequiredService<Triway.Pay.Api.CredentialLimits>().MaxActivePerTenant);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1001")]
    [InlineData("-1")]
    [InlineData("+5")]
    [InlineData(" 5")]
    [InlineData("5.0")]
    [InlineData("abc")]
    [InlineData("")]
    public void RejectsInvalidActiveCredentialLimitWithoutEcho(string value)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["Credentials:MaxActivePerTenant"] = value;
        var error = Assert.Throws<HostConfigurationException>(() => HostComposition.AddCredentialLimits(builder));
        Assert.Contains("Credentials:MaxActivePerTenant", error.Message);
        Assert.DoesNotContain("abc", error.Message);
    }

    [Fact]
    public async Task SystemDnsReturnsEmptyOnFailureAndCancellation()
    {
        var dns = new SystemDnsResolver();
        Assert.Empty(await dns.ResolveAsync(new string('a', 300), default));
        Assert.Empty(await dns.ResolveAsync("example.org", new CancellationToken(true)));
        Assert.Contains(IPAddress.Loopback, await dns.ResolveAsync("127.0.0.1", default));
    }

    [Fact]
    public void MissingConnectionFailsClosed() =>
        Assert.Contains("ConnectionStrings:Payments", Assert.Throws<HostConfigurationException>(() => Build(null)).Message);

    [Theory]
    [InlineData("Production", "Fake")]
    [InlineData("Staging", "Fake")]
    [InlineData("Development", null)]
    [InlineData("Development", "unknown")]
    public void RequiresExplicitDevelopmentFake(string environment, string? mode) =>
        Assert.Contains("Psp:Mode", Assert.Throws<HostConfigurationException>(() => Build(Offline, environment, mode)).Message);

    [Fact]
    public void RejectsBusyLoop() =>
        Assert.Throws<HostConfigurationException>(() => Build(Offline, interval: "0"));

    [Fact]
    public async Task HealthNeverLooksUpCredentialsEvenWithAuthorizationHeader()
    {
        var probe = new AuthenticationProbe();
        await using var app = Build(Offline, authenticator: probe);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.GetAsync("/health/ready")).StatusCode);
        Assert.Equal(0, probe.Calls);
        await app.StopAsync();
    }

    private sealed class AuthenticationProbe : ICredentialAuthenticator
    {
        public int Calls { get; private set; }

        public Task<AuthenticatedContext?> AuthenticateAsync(string bearerToken, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult<AuthenticatedContext?>(null);
        }
    }

    [Fact]
    public void LoggerKeepsOnlySanitizedFieldsAndExceptionType()
    {
        var sink = new LogProbe();
        var log = new OperationalLogger(sink);
        var error = new InvalidOperationException("untrusted text");
        log.TryError("dispatch.failed", error, new Dictionary<string, string>
        {
            ["deliveryId"] = "test-id", ["result"] = "re\r\ntry", ["payload"] = error.Message
        });
        Assert.Contains("deliveryId=test-id", sink.Text);
        Assert.Contains("result=retry", sink.Text);
        Assert.Contains("exceptionType=System.InvalidOperationException", sink.Text);
        Assert.DoesNotContain(error.Message, sink.Text);
        Assert.Null(sink.Exception);
    }

    private sealed class LogProbe : ILogger<OperationalLogger>
    {
        public string Text { get; private set; } = "";
        public Exception? Exception { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Text = formatter(state, exception);
            Exception = exception;
        }
    }

    [Fact]
    public async Task DevelopmentStartsWithoutDatabaseAndOnlyLivenessSucceeds()
    {
        await using var app = Build(Offline);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/health/live")).StatusCode);
        using var ready = await http.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Empty(await ready.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync($"/v1/payments/{Guid.NewGuid()}")).StatusCode);
        await app.StopAsync();
    }
    // Ressalvas 1, 2 e 4 da revisão independente (agy) do Host.
    [Theory]
    [InlineData("isto-nao-e-uma-connection-string")]
    [InlineData("Host=db;Port=nao-e-numero;Password=segredo123")]
    public void MalformedConnectionStringFailsAtStartupWithoutEchoingIt(string connection)
    {
        var error = Assert.Throws<HostConfigurationException>(() => Build(connection));

        Assert.DoesNotContain(connection, error.Message);
    }

    [Theory]
    [InlineData("migrate", "--urls=http://0.0.0.0:80")]
    [InlineData("--urls=http://0.0.0.0:80", "migrate")]
    [InlineData("migrate", "migrate")]
    public void MigrateCommandMixedWithOtherArgumentsIsRejectedInsteadOfStartingTheServer(params string[] args)
    {
        Assert.Throws<HostConfigurationException>(() => HostComposition.IsMigrateCommand(args));
    }

    [Fact]
    public void ProductionEnvironmentIsRefusedByTheRealComposition()
    {
        // Protege a guarda em Build, da qual depende o keyring de webhooks ser sempre nulo fora de Development.
        Assert.Throws<HostConfigurationException>(() => Build(Offline, environment: "Production", mode: "Fake"));
        Assert.Throws<HostConfigurationException>(() => Build(Offline, environment: "Production", mode: null));
    }

    [Fact]
    public void OnlyTheExactMigrateCommandSelectsMigration()
    {
        Assert.True(HostComposition.IsMigrateCommand(["migrate"]));
        Assert.False(HostComposition.IsMigrateCommand([]));
        Assert.False(HostComposition.IsMigrateCommand(["--urls=http://127.0.0.1:5000"]));
    }

}

public sealed class TenantDirectoryTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task PagesOnlyActiveIdsInStableOrder()
    {
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).Order().ToArray();
        await using var db = new PaymentsDbContext(postgres.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan) VALUES
            ({ids[2]}, 'Active', 'test'), ({ids[1]}, 'Suspended', 'test'), ({ids[0]}, 'Active', 'test')
            """);
        ITenantDirectory directory = new PostgresTenantDirectory(postgres.Options);
        var first = Assert.Single(await directory.ListActiveTenantIdsAsync(null, 1, default));
        Assert.Equal(ids[0], first.Value);
        var last = Assert.Single(await directory.ListActiveTenantIdsAsync(first, 5, default));
        Assert.Equal(ids[2], last.Value);
        Assert.Empty(await directory.ListActiveTenantIdsAsync(last, 5, default));
    }
}

public sealed class HostFlowTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private sealed class TransportProbe : IWebhookTransport
    {
        public int Calls { get; private set; }

        public string Signature { get; private set; } = "";
        public byte[] Body { get; private set; } = [];

        public Task<WebhookSendResult> SendAsync(ValidatedDestination destination, string eventId,
            ReadOnlyMemory<byte> body, string signatureHeader, CancellationToken cancellationToken)
        {
            Calls++;
            Signature = signatureHeader;
            Body = body.ToArray();
            return Task.FromResult(WebhookSendResult.Delivered);
        }
    }

    [Fact]
    public async Task OutboxSignsOnlyWithTheSubscribedTenantAndEndpoint()
    {
        await using var db = new PaymentsDbContext(postgres.Options);
        await using var app = HostTests.Build(db.Database.GetConnectionString());
        var services = app.Services;
        var policy = services.GetRequiredService<DestinationPolicy>();
        var endpoints = services.GetRequiredService<IWebhookEndpointStore>();
        var secrets = services.GetRequiredService<IWebhookSecretStore>();
        var provider = services.GetRequiredService<IWebhookKeyringProvider>();
        var tenant = Guid.NewGuid();
        var other = Guid.NewGuid();
        var endpoint = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var payload = "{}";
        var destination = (await policy.Evaluate("https://8.8.8.8/test")).Destination!;
        foreach (var owner in new[] { tenant, other })
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO tenants (id, status, plan) VALUES ({owner}, 'Active', 'test')");
            await endpoints.AddAsync(new WebhookEndpoint(endpoint, owner, destination, ["PaymentCaptured"],
                true, DateTimeOffset.UtcNow.AddHours(-1)));
        }
        using var foreign = await secrets.CreateAsync(other, endpoint);
        Assert.Null(await provider.GetAsync(tenant, endpoint));
        using var local = await secrets.CreateAsync(tenant, endpoint);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO outbox (event_id, tenant_id, type, version, aggregate_id, aggregate_version, payload, created_at, next_attempt_at)
            VALUES ({eventId}, {tenant}, 'PaymentCaptured', 1, {Guid.NewGuid()}, 2, CAST({payload} AS jsonb), now(), now())
            """);
        Assert.True(await services.GetRequiredService<OutboxRelay>().DispatchNextAsync(new TenantId(tenant)));
        Assert.Equal(endpoint, await db.Database.SqlQuery<Guid>($"""
            SELECT endpoint_id AS "Value" FROM webhook_deliveries
            WHERE tenant_id = {tenant} AND event_id = {eventId.ToString()} AND state = 'Pending'
            """).SingleAsync());
        var probe = new TransportProbe();
        var processor = ActivatorUtilities.CreateInstance<WebhookDeliveryProcessor>(services, probe);
        Assert.Equal(1, await processor.RunBatchAsync(tenant, 1));
        Assert.Equal(1, probe.Calls);
        Assert.Contains($",kid={local.KeyId},", probe.Signature);
        foreach (var owner in new[] { tenant, other })
        {
            var verifier = new WebhookVerifier((await provider.GetAsync(owner, endpoint))!, TimeProvider.System);
            Assert.Equal(owner == tenant ? WebhookVerificationResult.Valid : WebhookVerificationResult.UnknownKey,
                verifier.Verify(eventId.ToString(), probe.Body, probe.Signature));
        }
        await using var restarted = HostTests.Build(db.Database.GetConnectionString());
        await Assert.ThrowsAsync<WebhookSecretException>(() =>
            restarted.Services.GetRequiredService<IWebhookKeyringProvider>().GetAsync(tenant, endpoint));
    }

    [Theory]
    [InlineData("Production", "Fake", false)]
    [InlineData("Development", "unknown", false)]
    [InlineData("Development", "Fake", true)]
    public async Task WebhookWorkerDefersWithoutKeysAndBlocksLoopbackWithKeys(
        string environment, string mode, bool enabled)
    {
        var tenant = Guid.NewGuid();
        await using var db = new PaymentsDbContext(postgres.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan) VALUES ({tenant}, 'Active', 'test')
            """);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.Configuration["Psp:Mode"] = mode;
        builder.Services.AddSingleton(postgres.Options);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IOperationalLog>(NullOperationalLog.Instance);
        builder.Services.AddSingleton<ITenantDirectory, PostgresTenantDirectory>();
        HostComposition.AddWebhooks(builder);
        var probe = new TransportProbe();
        builder.Services.AddSingleton<IWebhookTransport>(probe);
        await using var app = builder.Build();
        var store = app.Services.GetRequiredService<IWebhookDeliveryStore>();
        var endpoint = Guid.NewGuid();
        const string url = "https://127.0.0.1/";
        await new WebhookEndpointStore(postgres.Options).AddAsync(WebhookEndpoint.Restore(
            endpoint, tenant, url, ["PaymentCaptured"], true, DateTimeOffset.UnixEpoch));
        if (enabled)
        {
            using var issued = await app.Services.GetRequiredService<IWebhookSecretStore>().CreateAsync(tenant, endpoint);
        }
        else
        {
            Assert.Null(app.Services.GetService<IWebhookSecretStore>());
            Assert.Null(app.Services.GetService<WebhookSecretCipher>());
            Assert.Null(app.Services.GetService<IKeyEncryptionKey>());
            Assert.Null(await app.Services.GetRequiredService<IWebhookKeyringProvider>().GetAsync(tenant, endpoint));
        }
        var id = await store.EnqueueAsync(new WebhookDelivery(tenant, "evt", url,
            "{}"u8, DateTimeOffset.UtcNow.AddSeconds(-1), endpoint));
        var worker = Assert.Single(app.Services.GetServices<IHostedService>().OfType<WebhookDeliveryService>());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await worker.StartAsync(timeout.Token);
        while (!await db.Database.SqlQuery<bool>($"""
            SELECT (updated_at > created_at) AS "Value" FROM webhook_deliveries
            WHERE tenant_id = {tenant} AND id = {id}
            """).SingleAsync(timeout.Token))
            await Task.Delay(50, timeout.Token);
        await worker.StopAsync(timeout.Token);
        var outcome = await db.Database.SqlQuery<string>($"""
            SELECT concat(state, '/', attempts, '/', last_result) AS "Value" FROM webhook_deliveries
            WHERE tenant_id = {tenant} AND id = {id}
            """).SingleAsync();
        Assert.Equal(enabled ? "Failed/1/Blocked" : "Pending/0/", outcome);
        Assert.Equal(0, probe.Calls);
    }

    private sealed record Response(Guid Id, string State);

    [Fact]
    public async Task HostedCycleConfirmsReservedRefundOnlyForItsOwner()
    {
        var tenant = new TenantId(Guid.NewGuid());
        var other = new TenantId(Guid.NewGuid());
        await using var db = new PaymentsDbContext(postgres.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan) VALUES
            ({tenant.Value}, 'Active', 'test'), ({other.Value}, 'Active', 'test')
            """);
        await using var app = HostTests.Build(db.Database.GetConnectionString());
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/health/ready")).StatusCode);
        var issuer = app.Services.GetRequiredService<ApiClientIssuer>();
        var owner = await issuer.IssueAsync(tenant, [Scopes.PaymentsRead, Scopes.PaymentsWrite, Scopes.RefundsWrite]);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", owner.TakeToken());

        var payment = await Post("/v1/payments", new { amountMinor = 1200, currency = "BRL", method = "pix" });
        var processor = app.Services.GetRequiredService<PaymentAttemptProcessor>();
        Assert.Equal(PaymentAttemptResult.Processed, await processor.ProcessAsync(tenant, payment.Id));
        var refund = await Post($"/v1/payments/{payment.Id}/refunds", new { amountMinor = 700, currency = "BRL" });
        Assert.Equal("requested", refund.State);
        var path = $"/v1/refunds/{refund.Id}";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while ((await http.GetFromJsonAsync<Response>(path, timeout.Token))?.State is "requested" or "processing")
            await Task.Delay(100, timeout.Token);
        var result = await http.GetFromJsonAsync<Response>(path);
        Assert.Equal("confirmed", result?.State);

        var outsider = await issuer.IssueAsync(other, [Scopes.PaymentsRead]);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", outsider.TakeToken());
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(path)).StatusCode);
        await app.StopAsync();

        async Task<Response> Post(string path, object body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            using var response = await http.SendAsync(request);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<Response>())!;
        }
    }
}
