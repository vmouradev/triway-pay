using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Triway.Pay.Host;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.Domain;
using Triway.Pay.Modules.Connect.Fake;
using Triway.Pay.Modules.Connect.HttpPsp;
using Triway.Pay.Modules.Connect.LocalPsp;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Reconciliation.Application;

namespace Triway.Pay.EndToEnd.Tests;

[Collection("Host environment")]
public sealed class LocalPspCompositionTests
{
    private static WebApplicationBuilder Builder(string? provider, string environment = "Development")
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.Configuration["ConnectionStrings:Payments"] = "Host=127.0.0.1;Port=1;Database=offline";
        builder.Configuration["Psp:Mode"] = "Fake";
        builder.Configuration["Psp:Provider"] = provider;
        builder.Configuration["Psp:LocalPsp:BaseUrl"] = "http://localhost:5081";
        builder.Configuration["Psp:LocalPsp:Token"] = Guid.NewGuid().ToString("N");
        return builder;
    }

    private static WebApplicationBuilder HttpBuilder(Guid tenant, string environment = "Development")
    {
        var builder = Builder(null, environment);
        builder.Configuration["Psp:Mode"] = "Http";
        builder.Configuration["Psp:Http:TenantId"] = tenant.ToString();
        builder.Configuration["Psp:Http:BaseAddress"] = "https://sandbox.invalid/";
        builder.Configuration["Psp:Http:Token"] = Guid.NewGuid().ToString("N");
        builder.Configuration["Psp:Http:StatusMap:paid"] = "Captured";
        return builder;
    }

    [Fact]
    public async Task Http_mode_resolves_only_its_tenant_and_preserves_the_original_account()
    {
        var tenant = new TenantId(Guid.NewGuid());
        await using var app = HostComposition.Build(HttpBuilder(tenant.Value));
        var resolver = app.Services.GetRequiredService<IPaymentAccountResolver>();
        var account = Assert.IsType<ResolvedPaymentAccount>(resolver.Resolve(tenant, ProviderCapability.Pix));
        Assert.IsType<HttpPspPaymentProvider>(account.Provider);
        var directory = app.Services.GetRequiredService<IProviderAccountDirectory>();
        Assert.Equal(account.AccountId, Assert.Single(directory.AccountsFor(tenant.Value, "httppsp")));
        Assert.Empty(directory.AccountsFor(tenant.Value, "localpsp"));
        Assert.Empty(directory.AccountsFor(Guid.NewGuid(), "httppsp"));
        Assert.Same(account.Provider, resolver.ResolveExisting(tenant, account.AccountId, ProviderCapability.Refund));
        var other = new TenantId(Guid.NewGuid());
        Assert.Null(resolver.Resolve(other, ProviderCapability.Pix));
        Assert.Null(resolver.ResolveExisting(other, account.AccountId, ProviderCapability.Pix));
        await using var restarted = HostComposition.Build(HttpBuilder(tenant.Value));
        Assert.NotNull(restarted.Services.GetRequiredService<IPaymentAccountResolver>()
            .ResolveExisting(tenant, account.AccountId, ProviderCapability.Pix));
    }

    [Theory]
    [InlineData("Psp:Http:Token", "")]
    [InlineData("Psp:Http:TenantId", "")]
    [InlineData("Psp:Http:StatusMap:paid", "1")]
    [InlineData("Psp:Http:TimeoutSeconds", "0")]
    [InlineData("Psp:Provider", "LocalPsp")]
    public void Http_mode_rejects_invalid_settings_without_exposing_credentials(string key, string value)
    {
        var builder = HttpBuilder(Guid.NewGuid());
        var token = builder.Configuration["Psp:Http:Token"]!;
        builder.Configuration[key] = value;
        var error = Assert.Throws<HostConfigurationException>(() => HostComposition.Build(builder));
        Assert.DoesNotContain(token, error.ToString());
        Assert.Contains("Psp:Http", error.Message);
    }

    [Fact]
    public void Http_mode_remains_development_only()
    {
        Assert.Throws<HostConfigurationException>(() => HostComposition.Build(HttpBuilder(Guid.NewGuid(), "Production")));
    }

    [Fact]
    public void Short_webhook_secret_fails_host_configuration_without_disclosure()
    {
        var builder = Builder("LocalPsp");
        builder.Configuration["App:LocalDev"] = "true";
        var secret = Guid.NewGuid().ToString("N")[..31];
        builder.Configuration["Webhook:Secret"] = secret;
        var error = Assert.Throws<HostConfigurationException>(() => HostComposition.Build(builder));
        Assert.Contains("32", error.Message);
        Assert.DoesNotContain(secret, error.Message);
    }

    [Theory]
    [InlineData("Fake", true, true, false)]
    [InlineData("LocalPsp", false, true, false)]
    [InlineData("LocalPsp", true, false, false)]
    [InlineData("LocalPsp", true, true, true)]
    public async Task Webhook_is_opt_in_and_authenticates_raw_body_before_accessing_database(
        string provider, bool configured, bool localDev, bool enabled)
    {
        var builder = Builder(provider);
        builder.Configuration["App:LocalDev"] = localDev.ToString();
        var secret = Guid.NewGuid().ToString("N");
        builder.Configuration["Webhook:Secret"] = configured ? secret : null;
        await using var app = HostComposition.Build(builder);
        var route = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().SingleOrDefault(endpoint => endpoint.RoutePattern.RawText == "/v1/psp/webhooks/localpsp");
        Assert.Equal(enabled, route != null);
        if (!enabled)
        {
            app.UseEndpoints(_ => { });
            await using var scope = app.Services.CreateAsyncScope();
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Request.Method = "POST";
            context.Request.Path = "/v1/psp/webhooks/localpsp";
            await ((IApplicationBuilder)app).Build()(context);
            Assert.Equal(404, context.Response.StatusCode);
            return;
        }

        var tenant = new TenantId(Guid.NewGuid());
        var account = app.Services.GetRequiredService<IPaymentAccountResolver>().Resolve(tenant, ProviderCapability.Pix)!;
        var target = new VerifiedTarget(tenant);
        await using var services = new ServiceCollection()
            .AddSingleton(app.Services.GetRequiredService<LocalWebhookVerifier>())
            .AddSingleton(app.Services.GetRequiredService<TimeProvider>())
            .AddSingleton(app.Services.GetRequiredService<Triway.Pay.SharedKernel.IOperationalLog>())
            .AddSingleton<ITenantDirectory>(target)
            .AddSingleton<IProviderUpdateHandler>(target)
            .AddLogging()
            .BuildServiceProvider();

        async Task<int> Invoke(string body, bool signed, bool chunked = false, bool duplicate = false)
        {
            var context = new DefaultHttpContext { RequestServices = services };
            var bytes = System.Text.Encoding.UTF8.GetBytes(body);
            context.Request.Body = new MemoryStream(bytes);
            if (chunked)
                context.Request.Headers.TransferEncoding = "chunked";
            context.Request.ContentType = "application/json";
            if (signed)
            {
                var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var hash = System.Security.Cryptography.HMACSHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret),
                    System.Text.Encoding.UTF8.GetBytes($"{time}.{body}"));
                context.Request.Headers["X-Local-Signature"] = $"t={time},v1={Convert.ToHexString(hash)}";
                if (duplicate)
                    context.Request.Headers.Append("X-Local-Signature", $"t={time},v1={Convert.ToHexString(hash)}");
            }
            await route!.RequestDelegate!(context);
            return context.Response.StatusCode;
        }

        Assert.Equal(413, await Invoke(new string('x', 4097), false));
        Assert.Equal(401, await Invoke("{", false));
        Assert.Equal(400, await Invoke("{", true));
        var fields = $"\"eventId\":\"{Guid.NewGuid()}\",\"accountId\":\"{account.AccountId:N}\",\"externalReference\":\"order\",\"type\":\"payment.updated\"";
        Assert.Equal(400, await Invoke("{" + fields + ",\"type\":\"payment.updated\"}", true));
        Assert.Equal(400, await Invoke("{" + fields + ",\"tenantId\":1}", true));
        Assert.Equal(401, await Invoke("{" + fields + "}", true, duplicate: true));
        Assert.Equal(0, target.Calls);
        Assert.Equal(204, await Invoke("{" + fields + "}", true));
        Assert.Equal(1, target.Calls);
        Assert.Equal(tenant, target.Scope);
        var padded = ("{" + fields + "}").PadRight(4096);
        Assert.Equal(204, await Invoke(padded, true, true));
        Assert.Equal(413, await Invoke(padded + " ", true, true));
        Assert.Equal(2, target.Calls);
        target.Fail = true;
        Assert.Equal(503, await Invoke(padded, true));
    }

    private sealed class VerifiedTarget(TenantId active) : ITenantDirectory, IProviderUpdateHandler
    {
        public bool Fail { get; set; }
        public int Calls { get; private set; }
        public TenantId Scope { get; private set; }

        public Task<IReadOnlyList<TenantId>> ListActiveTenantIdsAsync(TenantId? after, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TenantId>>([active]);

        public Task HandleAsync(string provider, Guid eventId, TenantId tenant, Guid accountId, string operationKey,
            CancellationToken ct)
        {
            Calls++;
            if (Fail)
                throw new TimeoutException();
            Scope = tenant;
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData(null, typeof(FakePaymentProvider))]
    [InlineData("Fake", typeof(FakePaymentProvider))]
    [InlineData("LocalPsp", typeof(LocalPspPaymentProvider))]
    public async Task Selects_provider_without_starting_workers(string? provider, Type expected)
    {
        var builder = Builder(provider);
        builder.Configuration["App:LocalDev"] = "true";
        await using var app = HostComposition.Build(builder);
        var resolver = app.Services.GetRequiredService<IPaymentAccountResolver>();
        var tenant = new TenantId(Guid.NewGuid());
        var account = resolver.Resolve(tenant, ProviderCapability.Pix)!;
        Assert.IsType(expected, account.Provider);
        Assert.Same(account.Provider, resolver.ResolveExisting(tenant, account.AccountId, ProviderCapability.Refund));
        Assert.Null(resolver.ResolveExisting(new(Guid.NewGuid()), account.AccountId, ProviderCapability.Pix));
        Assert.Equal(provider == "LocalPsp", app.Services.GetServices<IHostedService>().OfType<LocalPaymentDispatch>().Any());
    }

    [Theory]
    [InlineData("Production", "LocalPsp", "http://localhost")]
    [InlineData("Development", "other", "http://localhost")]
    [InlineData("Development", "LocalPsp", "https://localhost")]
    [InlineData("Development", "LocalPsp", "http://localhost@invalid.test")]
    [InlineData("Development", "LocalPsp", "http://127.0.0.1/path")]
    [InlineData("Development", "LocalPsp", "http://localhost", true)]
    public void Invalid_provider_fails_closed(string environment, string provider, string url, bool missing = false)
    {
        var builder = Builder(provider, environment);
        builder.Configuration["Psp:LocalPsp:BaseUrl"] = url;
        if (missing)
            builder.Configuration["Psp:LocalPsp:Token"] = null;
        var error = Assert.Throws<HostConfigurationException>(() => HostComposition.Build(builder));
        Assert.DoesNotContain(url, error.Message);
    }
}
