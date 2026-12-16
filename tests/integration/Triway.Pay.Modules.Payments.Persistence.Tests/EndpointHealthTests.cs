using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class EndpointHealthTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private readonly Guid tenant = Guid.NewGuid();
    private readonly Guid other = Guid.NewGuid();
    private readonly Guid id = Guid.NewGuid();
    private readonly WebhookDeliveryStore store = new(fixture.Options,
        catalog: new IntegrationEventCatalog([new WebhookEndpointDisabled()]));
    private const string Url = "https://example.org/test";
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    private async Task Seed(int count, int hours)
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        foreach (var owner in new[] { tenant, other })
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tenants (id,status,plan) VALUES ({owner},'Active','test')");
            await new WebhookEndpointStore(fixture.Options).AddAsync(
                WebhookEndpoint.Restore(id, owner, Url, ["PaymentCaptured"], true, Now));
        }
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE webhook_endpoints SET failure_streak_count = {count},
                failure_streak_started_at = clock_timestamp() - {TimeSpan.FromHours(hours)}
            WHERE tenant_id = {tenant} AND id = {id}
            """);
    }

    private Task<Guid> Queue() => store.EnqueueAsync(new(tenant, Guid.NewGuid().ToString(), Url, [1], Now, id));

    private async Task AssertHealth(Guid owner, int count, int notices)
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        Assert.True(await db.Database.SqlQuery<bool>($"""
            SELECT failure_streak_count = {count} AND (failure_streak_started_at IS NULL) = {count == 0}
                AND enabled = {notices == 0} AND (disabled_at IS NULL) = enabled
                AND (disabled_reason IS NULL) = enabled AS "Value"
            FROM webhook_endpoints WHERE tenant_id = {owner} AND id = {id}
            """).SingleAsync());
        if (notices == 1)
        {
            var notice = await db.Database.SqlQuery<Guid>($"""
                SELECT event_id AS "Value" FROM outbox
                WHERE tenant_id = {owner} AND aggregate_id = {id} AND type = 'WebhookEndpointDisabled'
                """).SingleAsync();
            var disabledAt = await db.Database.SqlQuery<DateTimeOffset>($"""
                SELECT disabled_at AS "Value" FROM webhook_endpoints WHERE tenant_id = {owner} AND id = {id}
                """).SingleAsync();
            Assert.Equal(WebhookEndpointDisabled.EventId(id, disabledAt), notice);
        }
        Assert.Equal(notices, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM outbox
            WHERE tenant_id = {owner} AND aggregate_id = {id} AND type = 'WebhookEndpointDisabled'
            """).SingleAsync());
    }

    [Theory]
    [InlineData(7, 121, 9, 0)]
    [InlineData(9, 119, 11, 0)]
    [InlineData(8, 120, 10, 1)]
    [InlineData(9, 121, 10, 1)]
    public async Task ConcurrentTerminalResultsSerializePerTenant(int initial, int hours, int expected, int notices)
    {
        await Seed(initial, hours);
        await Queue();
        await Queue();
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = 0;
        Task<int> Finish(WebhookSendResult outcome) => store.ProcessDueAsync(tenant, Now, 1, async (item, _) =>
        {
            if (Interlocked.Increment(ref ready) == 2)
                both.SetResult();
            await both.Task.WaitAsync(TimeSpan.FromSeconds(10));
            item.Record(outcome, Now, new(() => 1, maxAttempts: 1));
        });
        Assert.Equal(new[] { 1, 1 }, await Task.WhenAll(
            Finish(WebhookSendResult.PermanentFailure), Finish(WebhookSendResult.RetryableFailure)));
        await AssertHealth(tenant, expected, notices);
        await AssertHealth(other, 0, 0);
    }

    [Fact]
    public async Task FanOutRechecksAnActiveSubscriptionAtInsertion()
    {
        await Seed(9, 121);
        var endpoint = Assert.Single(await new WebhookEndpointStore(fixture.Options)
            .ListEnabledForEventAsync(tenant, "PaymentCaptured"));
        await Queue();
        Assert.Equal(1, await store.ProcessDueAsync(tenant, Now, 1, (item, _) =>
        {
            item.Record(WebhookSendResult.PermanentFailure, Now, new(() => 1));
            return Task.CompletedTask;
        }));
        await store.EnqueueIfEnabledAsync(new(tenant, "late", endpoint.Url, [1], Now, endpoint.Id), default);
        Assert.Equal(0, await store.ProcessDueAsync(tenant, Now, 1, (_, _) => Task.CompletedTask));
        await using var db = new PaymentsDbContext(fixture.Options);
        Assert.False(await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM webhook_deliveries WHERE tenant_id = {tenant} AND event_id = 'late'
            """).AnyAsync());
    }

    [Fact]
    public async Task PendingIgnoresFailureAndDeliveredClearsStreak()
    {
        await Seed(9, 121);
        await Queue();
        async Task Record(WebhookSendResult outcome, DateTimeOffset at) =>
            Assert.Equal(1, await store.ProcessDueAsync(tenant, at, 1, (item, _) =>
            {
                item.Record(outcome, at, new(() => 1));
                return Task.CompletedTask;
            }));
        await Record(WebhookSendResult.RetryableFailure, Now);
        await AssertHealth(tenant, 9, 0);
        await Record(WebhookSendResult.Delivered, Now.AddHours(1));
        await AssertHealth(tenant, 0, 0);
    }

    [Fact]
    public async Task OutboxRejectionRollsBackDeliveryAndEndpoint()
    {
        await Seed(9, 121);
        var delivery = await Queue();
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE outbox ADD CONSTRAINT reject_notice CHECK (type <> 'WebhookEndpointDisabled') NOT VALID
            """);
        try
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => store.ProcessDueAsync(tenant, Now, 1, (item, _) =>
            {
                item.Record(WebhookSendResult.PermanentFailure, Now, new(() => 1));
                return Task.CompletedTask;
            }));
            Assert.Equal("reject_notice", error.ConstraintName);
            await AssertHealth(tenant, 9, 0);
            Assert.True(await db.Database.SqlQuery<bool>($"""
                SELECT state = 'Pending' AND attempts = 0 AND locked_by IS NOT NULL AS "Value"
                FROM webhook_deliveries WHERE tenant_id = {tenant} AND id = {delivery}
                """).SingleAsync());
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE outbox DROP CONSTRAINT reject_notice");
        }
    }

    [Fact]
    public async Task MigrationPreservesExistingStatusWithoutInferringFailures()
    {
        const string previous = "20261214160000_RestrictWebhookRetirementMode";
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(await fixture.CreateEmptyDatabaseConnectionStringAsync()).Options;
        await using var db = new PaymentsDbContext(options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(previous);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan) VALUES ({tenant}, 'Active', 'test');
            INSERT INTO webhook_endpoints (tenant_id, id, url, event_types, enabled, created_at)
            VALUES ({tenant}, {id}, {Url}, ARRAY['PaymentCaptured'], true, now()),
                   ({tenant}, {Guid.NewGuid()}, {Url}, ARRAY['PaymentCaptured'], false, now())
            """);
        await migrator.MigrateAsync();
        Assert.Equal(2, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM webhook_endpoints
            WHERE tenant_id = {tenant} AND enabled = (id = {id}) AND enabled = (disabled_at IS NULL)
              AND disabled_reason IS NULL AND failure_streak_count = 0 AND failure_streak_started_at IS NULL
            """).SingleAsync());
        await migrator.MigrateAsync(previous);
        Assert.Equal(2, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM webhook_endpoints
            WHERE tenant_id = {tenant} AND enabled = (id = {id})
            """).SingleAsync());
    }

    [Fact]
    public async Task DatabaseRejectsIncoherentStatusAndUnknownReasons()
    {
        await Seed(9, 121);
        await using var db = new PaymentsDbContext(fixture.Options);
        async Task Reject(FormattableString sql) =>
            Assert.Equal(PostgresErrorCodes.CheckViolation,
                (await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(sql))).SqlState);
        FormattableString Disable(int count, TimeSpan duration) => $"""
            UPDATE webhook_endpoints
            SET enabled = false, disabled_at = now(), disabled_reason = {WebhookEndpointDisabled.ConsecutiveFailures},
                failure_streak_count = {count}, failure_streak_started_at = now() - {duration}
            WHERE tenant_id = {tenant} AND id = {id}
            """;
        var minimum = EndpointHealthPolicy.MinimumFailures;
        var window = EndpointHealthPolicy.MinimumDuration;
        await Reject(Disable(minimum - 1, window));
        await Reject(Disable(minimum, window - TimeSpan.FromSeconds(1)));
        await Reject($"UPDATE webhook_endpoints SET disabled_at = now() WHERE tenant_id = {tenant}");
        await Reject($"UPDATE webhook_endpoints SET enabled = false, disabled_at = now(), disabled_reason = 'other' WHERE tenant_id = {tenant}");
        await Reject($"UPDATE webhook_endpoints SET failure_streak_count = 0 WHERE tenant_id = {tenant}");
        Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync(Disable(minimum, window)));
        Assert.Empty(await new WebhookEndpointStore(fixture.Options).ListEnabledForEventAsync(tenant, "PaymentCaptured"));
    }
}
