using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Triway.Pay.Host;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.EndToEnd.Tests;

// ADR-032: operabilidade do Host (saúde, proxy confiável, cabeçalhos, trava de produção, encerramento).
[Collection("Host environment")]
public sealed class HostOperabilityTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Offline = "Host=127.0.0.1;Port=1;Database=offline;Timeout=1";
    private const string Path = "/v1/payments";

    private string Connection
    {
        get
        {
            using var db = new Triway.Pay.Modules.Payments.Persistence.PaymentsDbContext(postgres.Options);
            return db.Database.GetConnectionString()!;
        }
    }

    private static WebApplication Build(string? connection, Dictionary<string, string?>? settings = null,
        string environment = "Development")
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Configuration["ConnectionStrings:Payments"] = connection;
        builder.Configuration["Psp:Mode"] = "Fake";
        foreach (var name in new[] { "Anonymous", "Authenticated", "Webhook" })
            builder.Configuration[$"RateLimiting:{name}:PermitPerMinute"] = "1";
        foreach (var (key, value) in settings ?? [])
            builder.Configuration[key] = value;
        return HostComposition.Build(builder);
    }

    private static HttpClient Client(WebApplication app) => new() { BaseAddress = new Uri(app.Urls.Single()) };

    private static async Task<HttpStatusCode> Get(HttpClient http, string path, string? forwardedFor = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (forwardedFor is not null)
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        using var response = await http.SendAsync(request);
        return response.StatusCode;
    }

    // --- Saúde -------------------------------------------------------------------------------------

    [Fact]
    public async Task ReadyIsOkWhenDatabaseIsReachableAndMigrated()
    {
        await using var app = Build(Connection);
        await app.StartAsync();
        using var http = Client(app);
        Assert.Equal(HttpStatusCode.OK, await Get(http, "/health/live"));
        Assert.Equal(HttpStatusCode.OK, await Get(http, "/health/ready"));
        await app.StopAsync();
    }

    [Fact]
    public async Task ReadyIs503WithEmptyBodyWhenMigrationsAreMissing()
    {
        var empty = $"empty_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(Connection))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {empty}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var connection = new NpgsqlConnectionStringBuilder(Connection) { Database = empty }.ConnectionString;
        await using var app = Build(connection);
        await app.StartAsync();
        using var http = Client(app);
        Assert.Equal(HttpStatusCode.OK, await Get(http, "/health/live"));
        using var ready = await http.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Empty(await ready.Content.ReadAsStringAsync());
        await app.StopAsync();
    }

    [Fact]
    public async Task ProbesStayOutsideTheClientQuotaAndExposeNothing()
    {
        await using var app = Build(Connection);
        await app.StartAsync();
        using var http = Client(app);
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.OK, await Get(http, "/health/live"));
        using var response = await http.GetAsync("/health/live");
        Assert.Empty(await response.Content.ReadAsStringAsync());
        Assert.Empty(response.Headers.Server);
        Assert.False(response.Headers.Contains("X-Powered-By"));
        await app.StopAsync();
    }

    // --- Proxy confiável ---------------------------------------------------------------------------

    [Fact]
    public async Task ForgedForwardedForIsIgnoredByDefault()
    {
        await using var app = Build(Offline);
        await app.StartAsync();
        using var http = Client(app);
        Assert.Equal(HttpStatusCode.Unauthorized, await Get(http, Path, "198.51.100.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Get(http, Path, "198.51.100.2"));
        await app.StopAsync();
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.0/8")]
    [InlineData("203.0.113.9, ::1,127.0.0.1")]
    public async Task ForwardedForFromTrustedProxyPartitionsByClientIp(string proxies)
    {
        await using var app = Build(Offline, new() { ["Hosting:TrustedProxies"] = proxies });
        await app.StartAsync();
        using var http = Client(app);
        Assert.Equal(HttpStatusCode.Unauthorized, await Get(http, Path, "198.51.100.1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await Get(http, Path, "198.51.100.2"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Get(http, Path, "198.51.100.1"));
        await app.StopAsync();
    }

    [Fact]
    public async Task ForwardedForFromUnlistedOriginIsIgnored()
    {
        await using var app = Build(Offline, new() { ["Hosting:TrustedProxies"] = "203.0.113.9" });
        await app.StartAsync();
        using var http = Client(app);
        Assert.Equal(HttpStatusCode.Unauthorized, await Get(http, Path, "198.51.100.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Get(http, Path, "198.51.100.2"));
        await app.StopAsync();
    }

    [Fact]
    public async Task ForwardLimitDefaultsToOneHop()
    {
        await using var app = Build(Offline, new() { ["Hosting:TrustedProxies"] = "127.0.0.1" });
        await app.StartAsync();
        using var http = Client(app);
        // Com limite 1 só o último salto é consumido: a cadeia forjada à esquerda não muda a partição.
        Assert.Equal(HttpStatusCode.Unauthorized, await Get(http, Path, "10.9.9.1, 198.51.100.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Get(http, Path, "10.9.9.2, 198.51.100.1"));
        await app.StopAsync();
    }

    [Theory]
    [InlineData("Hosting:TrustedProxies", "segredo-nao-ip")]
    [InlineData("Hosting:TrustedProxies", "10.0.0.0/99")]
    [InlineData("Hosting:TrustedProxies", "127.0.0.1,segredo-nao-ip")]
    [InlineData("Hosting:ForwardLimit", "0")]
    [InlineData("Hosting:ForwardLimit", "6")]
    [InlineData("Hosting:ForwardLimit", "segredo")]
    [InlineData("Hosting:ShutdownSeconds", "4")]
    [InlineData("Hosting:ShutdownSeconds", "121")]
    [InlineData("Hosting:ShutdownSeconds", "segredo")]
    [InlineData("Hosting:RequireHttps", "segredo")]
    [InlineData("Hosting:ReadinessCacheSeconds", "31")]
    [InlineData("Hosting:ReadinessCacheSeconds", "segredo")]
    [InlineData("Hosting:AllowWideTrustedProxies", "segredo")]
    public void InvalidHostingSettingsFailStartupWithoutEchoingTheValue(string key, string value)
    {
        var error = Assert.Throws<HostConfigurationException>(() => Build(Offline, new() { [key] = value }));
        Assert.Contains(key, error.Message);
        Assert.DoesNotContain("segredo", error.Message);
        Assert.DoesNotContain("10.0.0.0", error.Message);
    }

    [Fact]
    public async Task TwoTrustedHopsResolveTheClientAndIgnoreForgedPrefixes()
    {
        await using var app = Build(Offline, new()
        {
            ["Hosting:TrustedProxies"] = "127.0.0.1,10.0.0.1", ["Hosting:ForwardLimit"] = "2"
        });
        await app.StartAsync();
        using var http = Client(app);
        Assert.Equal(HttpStatusCode.Unauthorized, await Get(http, Path, "198.51.100.1, 10.0.0.1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await Get(http, Path, "198.51.100.2, 10.0.0.1"));
        // O prefixo forjado à esquerda não é consumido: o cliente continua 198.51.100.1.
        Assert.Equal(HttpStatusCode.TooManyRequests, await Get(http, Path, "9.9.9.9, 198.51.100.1, 10.0.0.1"));
        await app.StopAsync();
    }

    [Theory]
    [InlineData("0.0.0.0/0", "false")]
    [InlineData("0.0.0.0/0", "true")]
    [InlineData("::/0", "true")]
    [InlineData("10.0.0.0/7", "false")]
    [InlineData("2001:db8::/31", "false")]
    public void WideOrCatchAllTrustedNetworksAreRefusedWithoutEchoingTheValue(string network, string allowWide)
    {
        var error = Assert.Throws<HostConfigurationException>(() => Build(Offline, new()
        {
            ["Hosting:TrustedProxies"] = network, ["Hosting:AllowWideTrustedProxies"] = allowWide
        }));
        Assert.Contains("Hosting:TrustedProxies", error.Message);
        Assert.DoesNotContain(network.Split('/')[0], error.Message);
    }

    [Theory]
    [InlineData("10.0.0.0/8", "false")]
    [InlineData("2001:db8::/32", "false")]
    [InlineData("10.0.0.0/7", "true")]
    [InlineData("2001:db8::/31", "true")]
    public void NetworksWithinTheLimitOrExplicitlyAllowedAreAccepted(string network, string allowWide)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Hosting:TrustedProxies"] = network, ["Hosting:AllowWideTrustedProxies"] = allowWide
        }).Build();
        Assert.Single(HostingOptions.Read(config).TrustedProxies);
    }

    // --- Cache da sonda de prontidão ---------------------------------------------------------------

    private sealed class CountingCheck(Func<HealthCheckResult> result, TaskCompletionSource? gate = null)
        : Microsoft.Extensions.Diagnostics.HealthChecks.IHealthCheck
    {
        public int Calls;

        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            if (gate is not null)
                await gate.Task;
            return result();
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private long millis;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => millis;
        public void Advance(TimeSpan by) => millis += (long)by.TotalMilliseconds;
    }

    [Fact]
    public async Task ConcurrentReadinessCallsShareASingleCheckWithinTheTtl()
    {
        var gate = new TaskCompletionSource();
        var inner = new CountingCheck(() => HealthCheckResult.Healthy(), gate);
        var clock = new ManualClock();
        var cached = new CachedHealthCheck(inner, TimeSpan.FromSeconds(3), clock);
        var calls = Enumerable.Range(0, 20).Select(_ => Task.Run(() => cached.CheckHealthAsync(new HealthCheckContext()))).ToArray();
        await Task.Delay(200);
        gate.SetResult();
        var results = await Task.WhenAll(calls);
        Assert.All(results, r => Assert.Equal(HealthStatus.Healthy, r.Status));
        Assert.Equal(1, inner.Calls);

        await cached.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(1, inner.Calls);
        clock.Advance(TimeSpan.FromSeconds(3.1));
        await cached.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(2, inner.Calls);
    }

    [Fact]
    public async Task UnhealthyResultIsCachedForTheSameTtl()
    {
        var inner = new CountingCheck(() => HealthCheckResult.Unhealthy());
        var clock = new ManualClock();
        var cached = new CachedHealthCheck(inner, TimeSpan.FromSeconds(3), clock);
        for (var i = 0; i < 5; i++)
            Assert.Equal(HealthStatus.Unhealthy, (await cached.CheckHealthAsync(new HealthCheckContext())).Status);
        Assert.Equal(1, inner.Calls);
        clock.Advance(TimeSpan.FromSeconds(4));
        await cached.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(2, inner.Calls);
    }

    [Fact]
    public async Task ZeroTtlDisablesTheReadinessCache()
    {
        var inner = new CountingCheck(() => HealthCheckResult.Healthy());
        var cached = new CachedHealthCheck(inner, TimeSpan.Zero, new ManualClock());
        for (var i = 0; i < 3; i++)
            await cached.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(3, inner.Calls);
    }

    [Fact]
    public async Task ReadinessCacheTtlIsConfigurable()
    {
        foreach (var (value, seconds) in new[] { (null, 3), ("0", 0), ("30", 30) })
        {
            var settings = new Dictionary<string, string?>();
            if (value is not null)
                settings["Hosting:ReadinessCacheSeconds"] = value;
            var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            Assert.Equal(TimeSpan.FromSeconds(seconds), HostingOptions.Read(config).ReadinessCache);
        }
        await Task.CompletedTask;
    }

    // --- Cabeçalhos de segurança -------------------------------------------------------------------

    [Theory]
    [InlineData(Path)]
    [InlineData("/rota-inexistente")]
    public async Task ApiResponsesCarryHardenedHeaders(string path)
    {
        await using var app = Build(Offline);
        await app.StartAsync();
        using var http = Client(app);
        using var response = await http.GetAsync(path);
        Assert.Equal("nosniff", Single(response, "X-Content-Type-Options"));
        Assert.Equal("no-referrer", Single(response, "Referrer-Policy"));
        Assert.Equal("default-src 'none'; frame-ancestors 'none'", Single(response, "Content-Security-Policy"));
        await app.StopAsync();
    }

    [Fact]
    public async Task AppKeepsItsOwnContentSecurityPolicy()
    {
        await using var app = Build(Offline);
        await app.StartAsync();
        using var http = Client(app);
        using var response = await http.GetAsync("/app/payments");
        var csp = Single(response, "Content-Security-Policy");
        Assert.Contains("style-src 'unsafe-inline'", csp);
        Assert.Contains("form-action 'self'", csp);
        await app.StopAsync();
    }

    [Fact]
    public async Task NoHstsInDevelopmentEvenWhenRequireHttpsIsSet()
    {
        await using var app = Build(Offline, new() { ["Hosting:RequireHttps"] = "true" });
        await app.StartAsync();
        using var http = Client(app);
        using var response = await http.GetAsync(Path);
        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
        await app.StopAsync();
    }

    [Theory]
    [InlineData("Production", "true", true)]
    [InlineData("Production", "false", false)]
    [InlineData("Production", null, false)]
    [InlineData("Development", "true", false)]
    public async Task HstsOnlyOutsideDevelopmentAndWhenRequireHttps(string environment, string? require, bool expected)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        if (require is not null)
            builder.Configuration["Hosting:RequireHttps"] = require;
        var hosting = HostingOptions.Read(builder.Configuration);
        await using var app = builder.Build();
        // O proxy termina o TLS: simula a requisição que o Kestrel enxergaria como HTTPS.
        app.Use((context, next) =>
        {
            context.Request.Scheme = "https";
            return next(context);
        });
        hosting.UseHsts(app);
        app.MapGet("/", () => Results.Ok());
        await app.StartAsync();
        using var http = Client(app);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Host = "api.example.test";
        using var response = await http.SendAsync(request);
        Assert.Equal(expected, response.Headers.Contains("Strict-Transport-Security"));
        await app.StopAsync();
    }

    private static string Single(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.Single() : "";

    // --- Trava de produção -------------------------------------------------------------------------

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("QualquerOutro")]
    public void NonDevelopmentRefusesToStartAndListsTheDevelopmentOnlyComponents(string environment)
    {
        var error = Assert.Throws<HostConfigurationException>(() => Build(Offline, environment: environment));
        foreach (var component in ProductionGuard.ComponentNames)
            Assert.Contains(component, error.Message);
        Assert.Contains("Psp:Mode", error.Message);
    }

    [Theory]
    [InlineData("Psp:Mode", "Fake", "PSP Fake")]
    [InlineData("Psp:Provider", "LocalPsp", "PSP local")]
    [InlineData("App:LocalDev", "true", "Login local")]
    public void EachConfiguredDevelopmentComponentIsNamedWithoutLeakingValues(string key, string value, string component)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [key] = value,
            ["Webhook:Secret"] = "valor-secreto-1234567890",
            ["Psp:LocalPsp:Token"] = "token-secreto-1234567890",
            ["ConnectionStrings:Payments"] = "Host=db;Password=senha-secreta"
        }).Build();
        var violations = ProductionGuard.Violations(config);
        Assert.Contains(violations, v => v.Name == component);
        var message = ProductionGuard.Message(violations);
        Assert.DoesNotContain("secreto", message);
        Assert.DoesNotContain("senha", message);
    }

    [Fact]
    public void VaultConfigurationRemovesTheDevelopmentKeyFromTheInventory()
    {
        var plain = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        var vault = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Webhooks:Vault:Address"] = "http://vault.invalid", ["Webhooks:Vault:KeyName"] = "k"
        }).Build();
        Assert.Contains(ProductionGuard.Violations(plain), v => v.Name == "KEK de desenvolvimento");
        foreach (var only in new[] { "Webhooks:Vault:Address", "Webhooks:Vault:KeyName" })
        {
            var partial = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { [only] = "x" }).Build();
            Assert.Contains(ProductionGuard.Violations(partial), v => v.Name == "KEK de desenvolvimento");
        }
        Assert.DoesNotContain(ProductionGuard.Violations(vault), v => v.Name == "KEK de desenvolvimento");
    }

    [Fact]
    public async Task DevelopmentStillStartsWithTheGuardActive()
    {
        await using var app = Build(Offline);
        await app.StartAsync();
        using var http = Client(app);
        Assert.Equal(HttpStatusCode.OK, await Get(http, "/health/live"));
        await app.StopAsync();
    }

    // --- Encerramento gracioso ---------------------------------------------------------------------

    [Theory]
    [InlineData(null, 30)]
    [InlineData("5", 5)]
    [InlineData("120", 120)]
    public async Task ShutdownTimeoutIsConfigurable(string? seconds, int expected)
    {
        var settings = new Dictionary<string, string?>();
        if (seconds is not null)
            settings["Hosting:ShutdownSeconds"] = seconds;
        await using var app = Build(Offline, settings);
        Assert.Equal(TimeSpan.FromSeconds(expected), app.Services.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout);
    }

    [Fact]
    public async Task DispatchServicesStopOnCancellationWithoutFaulting()
    {
        foreach (var blockInDispatch in new[] { true, false })
        {
            var entered = new TaskCompletionSource();
            var service = new ProbeService(blockInDispatch, entered);
            await service.StartAsync(CancellationToken.None);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await service.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(service.ExecuteTask!.IsCompleted);
            Assert.False(service.ExecuteTask.IsFaulted);
        }
    }

    [Fact]
    public async Task RealHostStopsQuicklyWithItsBackgroundServices()
    {
        await using var app = Build(Offline);
        await app.StartAsync();
        await app.StopAsync().WaitAsync(TimeSpan.FromSeconds(15));
    }

    private sealed class ProbeService(bool blockInDispatch, TaskCompletionSource entered) : TenantDispatchService(
        new TenantDispatchCycle(new OneTenant(), async (_, _, token) =>
        {
            entered.TrySetResult();
            if (blockInDispatch)
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
        }, NullOperationalLog.Instance, "probe.tenant_failed"),
        new DispatchSettings(TimeSpan.FromHours(1), 1), TimeProvider.System, NullOperationalLog.Instance, "probe.cycle_failed");

    private sealed class OneTenant : ITenantDirectory
    {
        public Task<IReadOnlyList<TenantId>> ListActiveTenantIdsAsync(TenantId? after, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TenantId>>(after is null ? [new TenantId(Guid.NewGuid())] : []);
    }
}
