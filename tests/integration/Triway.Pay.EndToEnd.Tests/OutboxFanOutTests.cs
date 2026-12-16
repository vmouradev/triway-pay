using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Triway.Pay.Host;
using Triway.Pay.Modules.Audit.Application;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Persistence;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.EndToEnd.Tests;

public sealed class OutboxFanOutTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Theory]
    [InlineData("IntervalSeconds", "4294968")]
    [InlineData("BatchSize", "0")]
    public void RejectsInvalidRelaySettings(string key, string value)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["OutboxRelay:" + key] = value;
        Assert.Contains(key, Assert.Throws<HostConfigurationException>(() => HostComposition.AddOutboxRelay(builder)).Message);
    }

    private sealed class FailingHandler : IEventHandler
    {
        public Task HandleAsync(IntegrationEvent message, CancellationToken cancellationToken) =>
            throw new InvalidOperationException();
    }

    private sealed class FailureClock(DateTimeOffset failedAt) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => failedAt;
    }

    [Fact]
    public async Task CorruptEndpointRowIsSkippedInsteadOfFailingTheWholeEvent()
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        await using var app = HostTests.Build(db.Database.GetConnectionString());
        var store = app.Services.GetRequiredService<IWebhookEndpointStore>();
        var tenant = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan) VALUES ({tenant}, 'Active', 'test');
            INSERT INTO webhook_endpoints (tenant_id, id, url, event_types, enabled, created_at)
            VALUES ({tenant}, {Guid.NewGuid()}, 'https://8.8.8.8/x', ARRAY['bad type'], true, now())
            """);

        Assert.Empty(await store.ListEnabledForEventAsync(tenant, "bad type"));
    }

    [Fact]
    public async Task DatabaseRejectsBlankEndpointUrl()
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        var tenant = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tenants (id, status, plan) VALUES ({tenant}, 'Active', 'test')");

        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO webhook_endpoints (tenant_id, id, url, event_types, enabled, created_at)
            VALUES ({tenant}, {Guid.NewGuid()}, '   ', ARRAY['PaymentCaptured'], true, now())
            """));
    }

    [Fact]
    public async Task RelayRetriesAfterHandlerFailureWithoutDuplicatingPendingDeliveries()
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        await using var app = HostTests.Build(db.Database.GetConnectionString());
        var services = app.Services;
        var store = services.GetRequiredService<IWebhookEndpointStore>();
        var policy = services.GetRequiredService<DestinationPolicy>();
        var tenant = Guid.NewGuid();
        var other = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var payload = "{}";
        var failedAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 60);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan) VALUES ({tenant}, 'Active', 'test'), ({other}, 'Active', 'test');
            INSERT INTO outbox (event_id, tenant_id, type, version, aggregate_id, aggregate_version, payload, created_at, next_attempt_at)
            VALUES ({eventId}, {tenant}, 'PaymentCaptured', 1, {Guid.NewGuid()}, 2, CAST({payload} AS jsonb), now() - interval '1 hour', {failedAt})
            """);

        async Task Add(Guid owner, string path, bool enabled, params string[] types)
        {
            var decision = await policy.Evaluate("https://8.8.8.8/" + path);
            await store.AddAsync(new WebhookEndpoint(Guid.NewGuid(), owner, decision.Destination!, types, enabled,
                DateTimeOffset.UtcNow.AddHours(-2)));
        }

        await Add(tenant, "a", true, "RefundConfirmed", "PaymentCaptured");
        await Add(tenant, "b", true, "PaymentCaptured");
        await Add(tenant, "c", false, "PaymentCaptured");
        await Add(tenant, "d", true, "RefundConfirmed");
        await Add(other, "e", true, "PaymentCaptured");
        var selected = await store.ListEnabledForEventAsync(tenant, "PaymentCaptured");
        Assert.Equal(["https://8.8.8.8/a", "https://8.8.8.8/b"], selected.Select(x => x.Url).Order());
        Assert.All(selected, x => Assert.Equal(tenant, x.TenantId));
        Assert.Single(await store.ListEnabledForEventAsync(other, "PaymentCaptured"));

        var publisher = new InProcessEventPublisher([.. services.GetServices<IEventHandler>(), new FailingHandler()]);
        var relay = new OutboxRelay(fixture.Options, publisher, new FailureClock(failedAt));
        await Assert.ThrowsAsync<InvalidOperationException>(() => relay.DispatchNextAsync(new TenantId(tenant)));
        Assert.NotNull(await relay.GetOldestPendingAgeAsync(new TenantId(tenant)));
        var retryAt = await db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT next_attempt_at AS "Value" FROM outbox
            WHERE tenant_id = {tenant} AND event_id = {eventId} AND attempts = 1
            """).SingleAsync();
        Assert.InRange(retryAt, failedAt.AddSeconds(15), failedAt.AddSeconds(30));
        Assert.False(await relay.DispatchNextAsync(new TenantId(tenant)));

        Task<List<Guid>> Pending() => db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM webhook_deliveries WHERE tenant_id = {tenant}
              AND state = 'Pending' AND event_id = {eventId.ToString()} ORDER BY id
            """).ToListAsync();

        var before = await Pending();
        Assert.Equal(2, before.Count);
        var worker = Assert.Single(services.GetServices<IHostedService>().OfType<OutboxRelayService>());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StartAsync(timeout.Token);
        try
        {
            while (await relay.GetOldestPendingAgeAsync(new TenantId(tenant), timeout.Token) is not null)
                await Task.Delay(25, timeout.Token);
        }
        finally
        {
            await worker.StopAsync(default);
        }
        Assert.Equal(before, await Pending());
        var audit = services.GetRequiredService<IAuditLogStore>();
        var leaves = await audit.ReadLeavesAsync("triway-dev", 10);
        Assert.Single(leaves, leaf => System.Text.Encoding.UTF8.GetString(leaf.CanonicalBytes).Contains(eventId.ToString("N")));
        Assert.Empty(await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM webhook_deliveries WHERE tenant_id = {other}
            """).ToListAsync());
        Assert.Equal(selected.Select(x => x.Url).Order(), await db.Database.SqlQuery<string>($"""
            SELECT destination_url AS "Value" FROM webhook_deliveries WHERE tenant_id = {tenant} ORDER BY destination_url
            """).ToListAsync());
    }
}
