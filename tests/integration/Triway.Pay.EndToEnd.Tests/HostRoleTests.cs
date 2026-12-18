using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Triway.Pay.Host;
using Triway.Pay.Modules.Audit;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Persistence;

namespace Triway.Pay.EndToEnd.Tests;

[Collection("Host environment")]
public sealed class HostRoleTests
{
    private static readonly string[] BackgroundServices =
        ["LocalPaymentDispatch", "OutboxRelayService", "RefundDispatchService", "WebhookDeliveryService"];

    private static WebApplicationBuilder Builder(string? role, bool IsKeyed = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Configuration["ConnectionStrings:Payments"] = "Host=127.0.0.1;Port=1;Database=offline";
        builder.Configuration["Psp:Mode"] = "Fake";
        builder.Configuration["Psp:Provider"] = "LocalPsp";
        builder.Configuration["Psp:LocalPsp:BaseUrl"] = "http://localhost:5081";
        builder.Configuration["Psp:LocalPsp:Token"] = Guid.NewGuid().ToString("N");
        builder.Configuration["App:LocalDev"] = "true";
        builder.Configuration["Role"] = role;
        if (IsKeyed)
        {
            builder.Configuration["Lab:AuditKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            builder.Configuration["Lab:WebhookKek"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            builder.Configuration["Lab:WebhookKekId"] = Guid.NewGuid().ToString("N");
        }
        return builder;
    }

    private static string[] Running(WebApplication app) =>
        [.. app.Services.GetServices<IHostedService>().Select(service => service.GetType().Name)
            .Where(BackgroundServices.Contains).Order()];

    private static bool IsRouted(WebApplication app, string prefix) =>
        ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Any(endpoint => endpoint.RoutePattern.RawText?.StartsWith(prefix, StringComparison.Ordinal) == true);

    [Theory]
    [InlineData(null, true, true)]
    [InlineData("", true, true)]
    [InlineData("all", true, true)]
    [InlineData("API", true, false)]
    [InlineData("worker", false, true)]
    public void Role_resolves_from_a_closed_list(string? value, bool IsApi, bool IsWorker)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Role"] = value }).Build();
        var plan = RolePlan.Read(configuration);
        Assert.Equal((IsApi, IsWorker), (plan.IsApi, plan.IsWorker));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("api,worker")]
    [InlineData(" api")]
    [InlineData("apix")]
    public void Unknown_role_fails_without_echoing_the_value(string value)
    {
        var error = Assert.Throws<HostConfigurationException>(() => HostComposition.Build(Builder(value)));
        Assert.Contains("Role", error.Message);
        Assert.DoesNotContain(value.Trim(), error.Message.Replace("api, worker ou all", ""));
    }

    [Fact]
    public async Task All_runs_every_background_service_and_serves_the_api()
    {
        await using var app = HostComposition.Build(Builder(null, IsKeyed: false));
        Assert.Equal(BackgroundServices, Running(app));
        Assert.True(IsRouted(app, "/v1/payments"));
    }

    [Fact]
    public async Task Empty_key_material_counts_as_absent_when_not_split()
    {
        var builder = Builder("all", IsKeyed: false);
        builder.Configuration["Lab:AuditKey"] = "";
        builder.Configuration["Lab:WebhookKek"] = "";
        builder.Configuration["Lab:WebhookKekId"] = "";
        await using var app = HostComposition.Build(builder);
        Assert.Equal(BackgroundServices, Running(app));
    }

    [Theory]
    [InlineData(null, typeof(PaymentIdempotencyService))]
    [InlineData("2", typeof(BatchingPaymentCreator))]
    public async Task Ingest_writers_setting_selects_the_payment_creator(string? writers, Type expected)
    {
        var builder = Builder("api");
        builder.Configuration["PaymentIngest:Writers"] = writers;
        await using var app = HostComposition.Build(builder);
        Assert.IsType(expected, app.Services.GetRequiredService<IPaymentCreator>());
    }

    [Theory]
    [InlineData("PaymentIngest:Writers", "0")]
    [InlineData("PaymentIngest:Writers", "17")]
    [InlineData("PaymentIngest:Writers", "x")]
    [InlineData("PaymentIngest:MaxBatchSize", "501")]
    public void Invalid_ingest_settings_fail_host_configuration(string setting, string value)
    {
        var builder = Builder("api");
        builder.Configuration["PaymentIngest:Writers"] = "2";
        builder.Configuration[setting] = value;
        Assert.Contains(setting, Assert.Throws<HostConfigurationException>(() => HostComposition.Build(builder)).Message);
    }

    [Fact]
    public async Task Api_serves_routes_and_runs_no_background_service()
    {
        await using var app = HostComposition.Build(Builder("api"));
        Assert.Empty(Running(app));
        Assert.True(IsRouted(app, "/v1/payments"));
    }

    [Fact]
    public async Task Worker_runs_every_background_service_and_serves_no_api_route()
    {
        await using var app = HostComposition.Build(Builder("worker"));
        Assert.Equal(BackgroundServices, Running(app));
        Assert.False(IsRouted(app, "/v1/payments"));
        Assert.False(IsRouted(app, "/v1/psp"));
        Assert.True(IsRouted(app, "/health/ready"));
    }

    [Theory]
    [InlineData("api")]
    [InlineData("worker")]
    public void Split_roles_require_shared_key_material(string role)
    {
        var error = Assert.Throws<HostConfigurationException>(() => HostComposition.Build(Builder(role, IsKeyed: false)));
        Assert.Contains("Lab:AuditKey", error.Message);
    }

    [Theory]
    [InlineData("Lab:AuditKey", "c2hvcnQ=")]
    [InlineData("Lab:WebhookKek", "nao-e-base64")]
    [InlineData("Lab:WebhookKekId", "abc")]
    public void Malformed_key_material_fails_without_disclosure(string setting, string value)
    {
        var builder = Builder("api");
        builder.Configuration[setting] = value;
        var error = Assert.Throws<HostConfigurationException>(() => HostComposition.Build(builder));
        Assert.Contains(setting, error.Message);
        Assert.DoesNotContain(value, error.Message);
    }

    [Fact]
    public void Identical_audit_and_kek_material_is_refused()
    {
        var builder = Builder("worker");
        builder.Configuration["Lab:WebhookKek"] = builder.Configuration["Lab:AuditKey"];
        Assert.Throws<HostConfigurationException>(() => HostComposition.Build(builder));
    }

    [Fact]
    public void Two_processes_with_the_same_material_agree_on_the_audit_pseudonym()
    {
        var material = RandomNumberGenerator.GetBytes(32);
        var input = "tenant|credential"u8.ToArray();
        Assert.Equal(new DevelopmentCommitmentKey(material).HmacSha256(input), new DevelopmentCommitmentKey(material).HmacSha256(input));
        Assert.NotEqual(new DevelopmentCommitmentKey().HmacSha256(input), new DevelopmentCommitmentKey().HmacSha256(input));
    }

    [Fact]
    public async Task A_second_process_opens_a_secret_wrapped_by_the_first()
    {
        var material = RandomNumberGenerator.GetBytes(32);
        var id = Guid.NewGuid().ToString("N");
        using var api = new DevelopmentKeyEncryptionKey("Development", material, id);
        using var worker = new DevelopmentKeyEncryptionKey("Development", material, id);
        var dek = RandomNumberGenerator.GetBytes(32);
        var wrapped = await api.WrapAsync(dek, "tenant|endpoint");
        Assert.Equal(id, wrapped.KekId);
        Assert.Equal(dek, await worker.UnwrapAsync(wrapped.KekId, wrapped.Bytes, "tenant|endpoint"));
    }
}
