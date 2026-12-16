using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Triway.Pay.Host;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Persistence;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.SharedKernel;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.EndToEnd.Tests;

public sealed class OutboxOperationsTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const string Read = "ops:outbox:read";
    private const string Write = "ops:outbox:write";
    private const string Reason = "Falha corrigida no consumidor";
    private readonly Guid platform = Guid.NewGuid();
    private readonly Guid target = Guid.NewGuid();
    private readonly Guid eventId = Guid.NewGuid();
    private readonly PaymentsDbContext db = new(postgres.Options);
    private readonly Probe probe = new();
    private readonly HttpClient http = new();
    private WebApplication app = null!;
    private ApiClientIssuer Issuer => app.Services.GetRequiredService<ApiClientIssuer>();
    private static string Path(Guid tenant) => $"/v1/ops/tenants/{tenant}/outbox";
    private string Dead => Path(target) + "/dead";
    private Task<HttpResponseMessage> Replay() => http.PostAsJsonAsync($"{Path(target)}/{eventId}/replay", new { reason = Reason });

    public async Task InitializeAsync()
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id,status,plan) VALUES ({platform},'Active','test'), ({target},'Active','test');
            INSERT INTO outbox (tenant_id,event_id,type,version,aggregate_id,aggregate_version,payload,created_at,
                                attempts,last_error_type,dead_at)
            VALUES ({target},{eventId},'PaymentCaptured',1,{Guid.NewGuid()},2,jsonb_build_object(),now(),20,'Failure',now())
            """);
    }

    private async Task Start(string? configuration)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Configuration["ConnectionStrings:Payments"] = db.Database.GetConnectionString();
        builder.Configuration["Psp:Mode"] = "Fake";
        builder.Configuration["Operations:PlatformTenantId"] = configuration;
        builder.Host.ConfigureContainer<IServiceCollection>(services =>
        {
            foreach (var worker in services.Where(d => d.ServiceType == typeof(IHostedService) &&
                         d.ImplementationFactory != null).ToArray())
                services.Remove(worker);
            services.AddSingleton<IOperationalLog>(probe);
            services.AddSingleton<IWebhookTransport>(probe);
        });
        app = HostComposition.Build(builder);
        await app.StartAsync();
        http.BaseAddress = new Uri(app.Urls.Single());
    }

    public async Task DisposeAsync()
    {
        http.Dispose();
        if (app != null)
            await app.DisposeAsync();
        await db.DisposeAsync();
    }

    private async Task<Guid> Use(Guid tenant, params string[] scopes)
    {
        var issued = await Issuer.IssueAsync(new(tenant), scopes);
        http.DefaultRequestHeaders.Authorization = new("Bearer", issued.TakeToken());
        return issued.Client.ClientId;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task DisabledWithoutPlatform(string? value)
    {
        await Start(value);
        await Assert.ThrowsAsync<ArgumentException>(() => Use(platform, Read));
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Dead)).StatusCode);
        await Use(platform, Scopes.PaymentsRead);
        Assert.Equal(HttpStatusCode.NotFound, (await Replay()).StatusCode);
    }

    [Theory]
    [InlineData("N")]
    [InlineData("B")]
    [InlineData("P")]
    [InlineData("padded")]
    public async Task OnlyCanonicalGuidEnablesPlatformOperations(string style)
    {
        await Start(style == "padded" ? $" {platform} " : platform.ToString(style));
        await Assert.ThrowsAsync<ArgumentException>(() => Use(platform, Read));
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Dead)).StatusCode);
    }

    [Fact]
    public async Task IsolatesScopesAtIssueAndOnEveryRequest()
    {
        await Start(platform.ToString());
        await Assert.ThrowsAsync<ArgumentException>(() => Use(target, Write));
        await Assert.ThrowsAsync<ArgumentException>(() => Use(platform, Read, Scopes.PaymentsRead));
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(Dead)).StatusCode);
        var merchant = await Use(target, Scopes.PaymentsRead, Scopes.WebhooksWrite);
        await Forbidden();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE api_clients SET scopes = ARRAY[{Read},{Write}] WHERE client_id = {merchant}");
        await Forbidden();
        await Use(platform, Read);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/v1/webhook-endpoints")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Replay()).StatusCode);
        await Use(platform, Write);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync(Dead)).StatusCode);
        await Use(platform, Read, Write);
        var missing = Path(Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(missing + "/dead")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync($"{missing}/{eventId}/replay", new { reason = Reason })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync($"{Path(platform)}/{eventId}/replay", new { reason = Reason })).StatusCode);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tenants SET status = 'Suspended' WHERE id = {platform}");
        await Forbidden();

        async Task Forbidden()
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync(Dead)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Replay()).StatusCode);
        }
    }

    [Fact]
    public async Task PagesOnlyMetadataInStableOrder()
    {
        await Start(platform.ToString());
        await Use(platform, Read);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO outbox (tenant_id,event_id,type,version,aggregate_id,aggregate_version,payload,created_at,
                                attempts,last_error_type,dead_at)
            SELECT {target}, gen_random_uuid(), 'PaymentCaptured',1,gen_random_uuid(),1,jsonb_build_object(),now(),
                   1,'Failure',now() FROM generate_series(1,51)
            """);
        var page = await http.GetFromJsonAsync<JsonElement>(Dead);
        var items = page.GetProperty("items");
        Assert.Equal(50, items.GetArrayLength());
        Assert.Equal(["attempts","createdAt","deadAt","eventType","id","lastErrorType","replayCount"],
            items[0].EnumerateObject().Select(p => p.Name).Order());
        var cursor = page.GetProperty("nextCursor").GetString();
        var next = await http.GetFromJsonAsync<JsonElement>($"{Dead}?cursor={cursor}&limit=100");
        Assert.Equal(JsonValueKind.Null, next.GetProperty("nextCursor").ValueKind);
        var expected = await db.Database.SqlQuery<Guid>($"""
            SELECT event_id AS "Value" FROM outbox WHERE tenant_id = {target} ORDER BY dead_at DESC, event_id
            """).ToListAsync();
        Assert.Equal(expected, items.EnumerateArray().Concat(next.GetProperty("items").EnumerateArray())
            .Select(item => item.GetProperty("id").GetGuid()));
        foreach (var query in new[] { "limit=0", "limit=101", "cursor=bad", "limit=abc" })
            Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync($"{Dead}?{query}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync($"{Path(platform)}/dead?cursor={cursor}")).StatusCode);
        Assert.Equal(0, (await http.GetFromJsonAsync<JsonElement>(Path(platform) + "/dead")).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task StrictReasonBeforeAnyMutation()
    {
        await Start(platform.ToString());
        await Use(platform, Write);
        var url = $"{Path(target)}/{eventId}/replay";
        foreach (var reason in new[] { "", " ", new string('a',201), "a\nb", "a\u2028b", "a\tb", "a\u200Bb", "a\uFEFFb", "a\u202Eb", "a\u2066b" })
            Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync(url, new { reason })).StatusCode);
        foreach (var json in new[] { "{}", """{"reason":"a","reason":"b"}""", """{"reason":"x","extra":1}""", """{"Reason":"x"}""", """{"reason":"a\ud800b"}""" })
            Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"))).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await Replay()).StatusCode);
    }

    [Fact]
    public async Task ConcurrentReplayAuditsOnceAndDeliversThroughFanOut()
    {
        await Start(platform.ToString());
        await Use(target, Scopes.WebhooksWrite);
        var created = await http.PostAsJsonAsync("/v1/webhook-endpoints",
            new { url = "https://8.8.8.8/hook", eventTypes = new[] { "PaymentCaptured" } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        // Only endpoints subscribed before the original event may receive it.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE webhook_endpoints SET created_at = now() - interval '1 day' WHERE tenant_id = {target}
            """);
        probe.Log.Clear();
        var client = await Use(platform, Write);
        var results = await Task.WhenAll(Replay(), Replay());
        var accepted = Assert.Single(results, r => r.StatusCode == HttpStatusCode.Accepted);
        Assert.DoesNotContain(Reason, await accepted.Content.ReadAsStringAsync());
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.NotFound, (await Replay()).StatusCode);
        Assert.Equal(Reason, await db.Database.SqlQuery<string>($"""
            SELECT reason AS "Value" FROM outbox_replays WHERE tenant_id = {target} AND event_id = {eventId}
                AND operator_tenant_id = {platform} AND operator_client_id = {client}
            """).SingleAsync());
        Assert.Equal(3, probe.Log.Count);
        Assert.All(probe.Log, entry =>
        {
            Assert.DoesNotContain(Reason, entry.Name + string.Join(" ", entry.Fields.Values));
            Assert.Equal(["clientId","eventId","result","tenantId"], entry.Fields.Keys.Order());
            Assert.Equal(client.ToString(), entry.Fields["clientId"]);
            Assert.Equal(target.ToString(), entry.Fields["tenantId"]);
        });
        Assert.True(await app.Services.GetRequiredService<OutboxRelay>().DispatchNextAsync(new(target)));
        Assert.Equal(1, await app.Services.GetRequiredService<WebhookDeliveryProcessor>().RunBatchAsync(target, 1));
        Assert.Equal(eventId.ToString(), probe.Delivered);
    }

    [Fact]
    public async Task AuditFailureRollsBackReplay()
    {
        await Start(platform.ToString());
        await Use(platform, Write);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE outbox_replays ADD CONSTRAINT reject_test CHECK (false) NOT VALID");
        try
        {
            Assert.Equal(HttpStatusCode.InternalServerError, (await Replay()).StatusCode);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE outbox_replays DROP CONSTRAINT reject_test");
        }
        Assert.Equal(1, await app.Services.GetRequiredService<OutboxRelay>().CountDeadAsync(new(target)));
    }

    [Fact]
    public async Task RepeatedQuarantineStopsAtFive()
    {
        await Start(platform.ToString());
        await Use(platform, Read, Write);
        var relay = new OutboxRelay(postgres.Options, new Failure(), TimeProvider.System, new(maxAttempts: 1));
        for (var count = 1; count <= 5; count++)
        {
            Assert.Equal(HttpStatusCode.Accepted, (await Replay()).StatusCode);
            await Assert.ThrowsAsync<InvalidOperationException>(() => relay.DispatchNextAsync(new(target)));
            var item = (await http.GetFromJsonAsync<JsonElement>(Dead)).GetProperty("items")[0];
            Assert.Equal(count, item.GetProperty("replayCount").GetInt32());
            Assert.Equal(1, item.GetProperty("attempts").GetInt32());
        }
        Assert.Equal(HttpStatusCode.Conflict, (await Replay()).StatusCode);
        Assert.Equal(1, await relay.CountDeadAsync(new(target)));
    }

    private sealed class Failure : IEventPublisher
    {
        public Task PublishAsync(IntegrationEvent message, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }

    private sealed class Probe : IOperationalLog, IWebhookTransport
    {
        public readonly ConcurrentQueue<(string Name, IReadOnlyDictionary<string,string> Fields)> Log = new();
        public string? Delivered;
        public void Error(string eventName, IReadOnlyDictionary<string,string> fields) => Log.Enqueue((eventName, fields));
        public Task<WebhookSendResult> SendAsync(ValidatedDestination destination, string eventId,
            ReadOnlyMemory<byte> body, string signatureHeader, CancellationToken cancellationToken)
        {
            Delivered = eventId;
            return Task.FromResult(WebhookSendResult.Delivered);
        }
    }
}
