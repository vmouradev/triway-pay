using Microsoft.EntityFrameworkCore;
using Npgsql;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class WebhookDeliveryStoreTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private readonly WebhookDeliveryStore store = new(fixture.Options);
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    private async Task<Guid> Tenant()
    {
        var id = Guid.NewGuid();
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO tenants (id, status, plan) VALUES ({id}, 'Active', 'test')");
        return id;
    }

    private Task<Guid> Add(Guid tenant, string path = "a", byte value = 42) =>
        store.EnqueueAsync(new WebhookDelivery(tenant, "evt", "https://example.org/" + path, [value], Now), default);

    private static Task Complete(WebhookDelivery item, CancellationToken token) => CompleteAt(Now)(item, token);

    private static Func<WebhookDelivery, CancellationToken, Task> CompleteAt(DateTimeOffset at) => (item, _) =>
    {
        item.Record(WebhookSendResult.Delivered, at, new(() => 1));
        return Task.CompletedTask;
    };

    [Fact]
    public async Task RedeliveryRespectsCreationAheadOfDatabaseClock()
    {
        var tenant = await Tenant();
        var endpoint = Guid.NewGuid();
        const string url = "https://example.org/hook";
        await new WebhookEndpointStore(fixture.Options).AddAsync(
            WebhookEndpoint.Restore(endpoint, tenant, url, ["PaymentCaptured"], true, Now));
        await using var db = new PaymentsDbContext(fixture.Options);
        var future = await db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT clock_timestamp() + interval '1 hour' AS "Value"
            """).SingleAsync();
        var id = await store.EnqueueAsync(new(tenant, "evt", url, [42], future, endpoint));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE webhook_deliveries SET state = 'Delivered', last_result = 'Delivered',
                attempts = 1, next_attempt_at = NULL WHERE tenant_id = {tenant} AND id = {id}
            """);

        var result = await new DeliveryManagementStore(fixture.Options).RedeliverAsync(tenant, endpoint, id, default);
        Assert.Equal(RedeliveryOutcome.Accepted, result.Outcome);
        Assert.Equal(future, result.Delivery!.CreatedAt);
        Assert.Equal(future, result.Delivery.UpdatedAt);
        Assert.Equal(result.Delivery.UpdatedAt, result.Delivery.NextAttemptAt);
    }

    [Fact]
    public async Task RedeliveryCheckMatchesPolicy()
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        var definition = await db.Database.SqlQuery<string>($"""
            SELECT pg_get_constraintdef(oid) AS "Value" FROM pg_constraint
            WHERE conrelid = 'webhook_deliveries'::regclass AND contype = 'c'
              AND pg_get_constraintdef(oid) LIKE '%redelivery_count%'
            """).SingleAsync();
        Assert.Equal($"CHECK (((redelivery_count >= 0) AND (redelivery_count <= {RedeliveryPolicy.MaxRedeliveries})))", definition);
    }

    [Fact]
    public async Task SameUrlOnTwoEndpointsOfOneTenantEnqueuesOneDeliveryEachAndStaysIdempotentPerEndpoint()
    {
        var tenant = await Tenant();
        const string url = "https://example.org/shared";
        var endpoints = new WebhookEndpointStore(fixture.Options);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        await endpoints.AddAsync(WebhookEndpoint.Restore(a, tenant, url, ["PaymentCaptured"], true, Now));
        await endpoints.AddAsync(WebhookEndpoint.Restore(b, tenant, url, ["PaymentCaptured"], true, Now));
        var first = await store.EnqueueAsync(new WebhookDelivery(tenant, "evt-shared", url, [1], Now, a));
        var second = await store.EnqueueAsync(new WebhookDelivery(tenant, "evt-shared", url, [1], Now, b));
        Assert.NotEqual(first, second);
        Assert.Equal(first, await store.EnqueueAsync(new WebhookDelivery(tenant, "evt-shared", url, [1], Now, a)));
        Assert.Equal(second, await store.EnqueueAsync(new WebhookDelivery(tenant, "evt-shared", url, [1], Now, b)));
        var legacy = await store.EnqueueAsync(new WebhookDelivery(tenant, "evt-shared", url, [1], Now));
        Assert.Equal(legacy, await store.EnqueueAsync(new WebhookDelivery(tenant, "evt-shared", url, [1], Now)));
    }

    [Fact]
    public async Task EndpointSurvivesReplayQuarantineAndCompletionAndMustBelongToTenant()
    {
        var tenant = await Tenant();
        var other = await Tenant();
        var endpoint = Guid.NewGuid();
        const string url = "https://example.org/a";
        await new WebhookEndpointStore(fixture.Options).AddAsync(WebhookEndpoint.Restore(
            endpoint, tenant, url, ["PaymentCaptured"], true, Now));
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            store.EnqueueAsync(new WebhookDelivery(other, "evt", url, [1], Now, endpoint)));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
        var id = await store.EnqueueAsync(new WebhookDelivery(tenant, "evt", url, [1], Now, endpoint));
        Assert.Equal(id, await store.EnqueueAsync(new WebhookDelivery(tenant, "evt", url, [1], Now, endpoint)));
        Guid? reserved = null;
        Assert.Equal(0, await store.ProcessDueAsync(tenant, Now, 1, (item, _) =>
        {
            reserved = item.EndpointId;
            throw new IOException();
        }));
        Assert.Equal(endpoint, reserved);
        var due = Now.AddMinutes(1);
        Assert.Equal(1, await store.ProcessDueAsync(tenant, due, 1, (item, token) =>
        {
            Assert.Equal(endpoint, item.EndpointId);
            Assert.Equal(0, item.Attempts);
            return CompleteAt(due)(item, token);
        }));
        await using var db = new PaymentsDbContext(fixture.Options);
        Assert.Equal(endpoint, await db.Database.SqlQuery<Guid>($"""
            SELECT endpoint_id AS "Value" FROM webhook_deliveries
            WHERE tenant_id = {tenant} AND id = {id} AND state = 'Delivered' AND locked_by IS NULL
            """).SingleAsync());
    }

    [Fact]
    public void LeaseBoundsAreInclusive()
    {
        _ = new WebhookDeliveryStore(fixture.Options, TimeSpan.FromSeconds(5));
        _ = new WebhookDeliveryStore(fixture.Options, TimeSpan.FromMinutes(30));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new WebhookDeliveryStore(fixture.Options, TimeSpan.FromSeconds(5).Subtract(TimeSpan.FromTicks(1))));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new WebhookDeliveryStore(fixture.Options, TimeSpan.FromMinutes(30).Add(TimeSpan.FromTicks(1))));
    }

    [Fact]
    public async Task ActiveReplacementLeaseSurvivesLateCompletion()
    {
        var tenant = await Tenant();
        var id = await Add(tenant);
        var owner = Guid.NewGuid();
        await using var db = new PaymentsDbContext(fixture.Options);
        db.Database.SetCommandTimeout(3);
        Assert.Equal(0, await store.ProcessDueAsync(tenant, Now, 1, async (item, token) =>
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE webhook_deliveries SET locked_by = {owner}
                WHERE tenant_id = {tenant} AND id = {id}
                """, token);
            await Complete(item, token);
        }));
        Assert.True(await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM webhook_deliveries WHERE tenant_id = {tenant} AND id = {id}
                AND locked_by = {owner} AND locked_until > clock_timestamp() AND attempts = 0) AS "Value"
            """).SingleAsync());
    }

    private async Task Expire(Guid tenant, Guid id)
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        db.Database.SetCommandTimeout(3);
        Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE webhook_deliveries SET locked_until = clock_timestamp()
            WHERE tenant_id = {tenant} AND id = {id} AND locked_by IS NOT NULL
            """));
    }

    [Fact]
    public async Task CallbackCanReuseOnlyPoolConnectionAndUpdateReservedRow()
    {
        var tenant = await Tenant();
        var id = await Add(tenant);
        await using var source = new PaymentsDbContext(fixture.Options);
        var connection = new NpgsqlConnectionStringBuilder(source.Database.GetConnectionString())
            { MaxPoolSize = 1, Timeout = 3, CommandTimeout = 3 };
        var options = new DbContextOptionsBuilder<PaymentsDbContext>().UseNpgsql(connection.ConnectionString).Options;
        var worker = new WebhookDeliveryStore(options);
        Assert.Equal(1, await worker.ProcessDueAsync(tenant, Now, 1, async (item, token) =>
        {
            await using var db = new PaymentsDbContext(options);
            Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE webhook_deliveries SET attempts = attempts
                WHERE tenant_id = {tenant} AND id = {id} AND locked_by IS NOT NULL
                  AND locked_until BETWEEN clock_timestamp() + interval '110 seconds'
                                       AND clock_timestamp() + interval '120 seconds'
                """, token));
            await Complete(item, token);
        }));
    }

    [Fact]
    public async Task ExpiredResultIsSkippedUntilNextBatchWhileOtherItemsProgress()
    {
        var tenant = await Tenant();
        await Add(tenant);
        await Add(tenant, "other");
        var seen = new List<Guid>();
        var count = await store.ProcessDueAsync(tenant, Now, 2, async (item, token) =>
        {
            seen.Add(item.Id);
            if (seen.Count == 1)
                await Expire(tenant, item.Id);
            await Complete(item, token);
        });
        Assert.Equal(1, count);
        Assert.Equal(2, seen.Distinct().Count());
        Assert.Equal(1, await store.ProcessDueAsync(tenant, Now, 2, (item, token) =>
        {
            Assert.Equal(seen[0], item.Id);
            Assert.Equal(0, item.Attempts);
            return Complete(item, token);
        }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StaleWorkerCannotOverwriteNewOwnerOrQuarantineItsRetry(bool fail)
    {
        var tenant = await Tenant();
        var id = await Add(tenant);
        var reclaimed = 0;
        Assert.Equal(0, await store.ProcessDueAsync(tenant, Now, 1, async (item, token) =>
        {
            await Expire(tenant, id);
            reclaimed = await new WebhookDeliveryStore(fixture.Options).ProcessDueAsync(tenant, Now, 1, (other, _) =>
            {
                other.Record(WebhookSendResult.RetryableFailure, Now, new(() => 1));
                return Task.CompletedTask;
            });
            if (fail) throw new IOException();
            await Complete(item, token);
        }));
        Assert.Equal(1, reclaimed);
        Assert.Equal(0, await store.ProcessDueAsync(tenant, Now.AddSeconds(29), 1, CompleteAt(Now.AddSeconds(29))));
        Assert.Equal(1, await store.ProcessDueAsync(tenant, Now.AddSeconds(30), 1, (item, token) =>
        {
            Assert.Equal(id, item.Id);
            Assert.Equal(1, item.Attempts);
            return CompleteAt(Now.AddSeconds(30))(item, token);
        }));
    }

    [Fact]
    public async Task DatabaseRejectsPartialAndTerminalLeases()
    {
        var tenant = await Tenant();
        await Add(tenant);
        await using var db = new PaymentsDbContext(fixture.Options);
        async Task Reject(FormattableString sql)
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(sql));
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        }
        await Reject($"UPDATE webhook_deliveries SET locked_by = {Guid.NewGuid()} WHERE tenant_id = {tenant}");
        await Reject($"UPDATE webhook_deliveries SET locked_until = now() WHERE tenant_id = {tenant}");
        Assert.Equal(1, await store.ProcessDueAsync(tenant, Now, 1, Complete));
        await Reject($"""
            UPDATE webhook_deliveries SET locked_by = {Guid.NewGuid()}, locked_until = now() WHERE tenant_id = {tenant}
            """);
    }

    [Fact]
    public async Task ConcurrentEnqueuePreservesOriginalPayloadAndTenantScope()
    {
        var a = await Tenant();
        var b = await Tenant();
        var ids = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Add(a)));
        var id = Assert.Single(ids.Distinct());
        Assert.Equal(id, await Add(a, value: 9));
        Assert.NotEqual(id, await Add(b));
        Assert.NotEqual(id, await Add(a, "b"));
        Assert.Equal(2, await store.ProcessDueAsync(a, Now, 5, (item, token) =>
        {
            Assert.Equal(a, item.TenantId);
            Assert.Equal(42, item.Body.Span[0]);
            return Complete(item, token);
        }, default));
        Assert.Equal(1, await store.ProcessDueAsync(b, Now, 5, Complete, default));
        Assert.Equal(id, await Add(a));
        Assert.Equal(0, await store.ProcessDueAsync(a, Now, 5, Complete, default));
    }

    [Fact]
    public async Task ConcurrentWorkerSkipsLockedRowAndCommitsOtherDelivery()
    {
        var tenant = await Tenant();
        await Add(tenant);
        await Add(tenant, "other");
        Guid locked = default;
        Assert.Equal(1, await store.ProcessDueAsync(tenant, Now, 1, async (item, token) =>
        {
            locked = item.Id;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Assert.Equal(1, await store.ProcessDueAsync(tenant, Now, 2, (other, ct) =>
            {
                Assert.NotEqual(locked, other.Id);
                return Complete(other, ct);
            }, timeout.Token));
            await Complete(item, token);
        }, default));
        Assert.Equal(0, await store.ProcessDueAsync(tenant, Now, 2, Complete, default));
    }

    [Fact]
    public async Task RetrySurvivesCancellationAfterSendAndQuarantineReleasesLease()
    {
        var tenant = await Tenant();
        await Add(tenant);
        Assert.Equal(0, await store.ProcessDueAsync(tenant, Now, 1, (_, _) => throw new IOException(), default));
        Assert.Equal(1, await store.ProcessDueAsync(tenant, Now.AddMinutes(1), 1, CompleteAt(Now.AddMinutes(1)), default));
        await Add(tenant, "b");
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.ProcessDueAsync(tenant, Now, 1, (item, _) =>
        {
            stop.Cancel();
            item.Record(WebhookSendResult.RetryableFailure, Now, new(() => 1));
            return Task.CompletedTask;
        }, stop.Token));
        Assert.Equal(0, await store.ProcessDueAsync(tenant, Now, 1, Complete, default));
        Assert.Equal(1, await store.ProcessDueAsync(tenant, Now.AddSeconds(30), 1, (item, _) =>
        {
            Assert.Equal(1, item.Attempts);
            Assert.Equal(WebhookSendResult.RetryableFailure, item.LastResult);
            item.Record(WebhookSendResult.RetryableFailure, Now.AddSeconds(30), new(() => 1, 2));
            Assert.Equal(WebhookDeliveryState.Exhausted, item.State);
            return Task.CompletedTask;
        }, default));
    }

    [Fact]
    public async Task DeferralBeforeFirstSendPreservesNullResult()
    {
        var tenant = await Tenant();
        await Add(tenant);
        Assert.Equal(1, await store.ProcessDueAsync(tenant, Now, 1, (item, _) =>
        {
            item.Defer(Now, TimeSpan.FromMinutes(1));
            return Task.CompletedTask;
        }));
        Assert.Equal(0, await store.ProcessDueAsync(tenant, Now, 1, Complete));
        Assert.Equal(1, await store.ProcessDueAsync(tenant, Now.AddMinutes(1), 1, (item, _) =>
        {
            Assert.Equal(0, item.Attempts);
            Assert.Null(item.LastResult);
            item.Record(WebhookSendResult.Delivered, Now.AddMinutes(1), new(() => 1));
            return Task.CompletedTask;
        }));
    }

    [Fact]
    public async Task MigrationIndexesPendingWorkAndBoundsBody()
    {
        var tenant = await Tenant();
        await Add(tenant);
        await using var db = new PaymentsDbContext(fixture.Options);
        var index = await db.Database.SqlQueryRaw<string>("""
            SELECT indexdef AS "Value" FROM pg_indexes WHERE tablename = 'webhook_deliveries'
                AND indexname = 'ix_webhook_deliveries_due'
            """).SingleAsync();
        Assert.Contains("(tenant_id, next_attempt_at, id) WHERE", index);
        Assert.Contains("'Pending'", index);
        var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE webhook_deliveries SET body = {new byte[262145]} WHERE tenant_id = {tenant}"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
    }

    [Fact]
    public async Task UnexpectedCallbackFailureQuarantinesTheRowAndDoesNotBlockTheQueue()
    {
        var tenant = await Tenant();
        await Add(tenant, "first");
        await Add(tenant, "second");
        var seen = new List<string>();

        var processed = await store.ProcessDueAsync(tenant, Now, 5, (item, token) =>
        {
            seen.Add(item.DestinationUrl);
            return item.DestinationUrl.EndsWith("first") ? throw new IOException() : Complete(item, token);
        }, default);

        Assert.Equal(1, processed);
        Assert.Equal(2, seen.Count);
        Assert.Equal(0, await store.ProcessDueAsync(tenant, Now.AddSeconds(30), 5, Complete, default));
        Assert.Equal(1, await store.ProcessDueAsync(tenant, Now.AddMinutes(1), 5, CompleteAt(Now.AddMinutes(1)), default));
    }

    [Fact]
    public async Task DatabaseRejectsOverlongUrls()
    {
        var tenant = await Tenant();
        await using var db = new PaymentsDbContext(fixture.Options);
        var url = "https://example.org/" + new string('a', 2048);

        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO webhook_deliveries (id, tenant_id, event_id, destination_url, body, state, attempts,
                created_at, updated_at, next_attempt_at)
            VALUES ({Guid.NewGuid()}, {tenant}, 'evt', {url}, '\x01'::bytea, 'Pending', 0, now(), now(), now())
            """));
    }

    [Theory]
    [InlineData("Delivered", "Delivered")]
    [InlineData("Failed", "Blocked")]
    [InlineData("Exhausted", "RetryableFailure")]
    public async Task OnlyOneRestartWinsAndPreservesOriginal(string state, string result)
    {
        var tenant = await Tenant();
        var endpoint = Guid.NewGuid();
        const string url = "https://example.org/hook";
        await new WebhookEndpointStore(fixture.Options).AddAsync(
            WebhookEndpoint.Restore(endpoint, tenant, url, ["PaymentCaptured"], true, Now));
        var id = await store.EnqueueAsync(new(tenant, "evt", url, [42], Now, endpoint));
        var admin = new DeliveryManagementStore(fixture.Options);
        Task<RedeliveryResult> Restart() => admin.RedeliverAsync(tenant, endpoint, id, default);
        Assert.Equal(RedeliveryOutcome.Conflict, (await Restart()).Outcome);
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE webhook_deliveries SET state = {state}, last_result = {result}, attempts = 3,
                next_attempt_at = NULL, redelivery_count = 9 WHERE tenant_id = {tenant} AND id = {id}
            """);
        Assert.Equal(RedeliveryOutcome.NotFound, (await admin.RedeliverAsync(await Tenant(), endpoint, id, default)).Outcome);
        Assert.Equal(RedeliveryOutcome.NotFound, (await admin.RedeliverAsync(tenant, Guid.NewGuid(), id, default)).Outcome);
        var outcomes = await Task.WhenAll(Restart(), Restart());
        Assert.Single(outcomes, x => x.Outcome == RedeliveryOutcome.Conflict);
        var accepted = Assert.Single(outcomes, x => x.Outcome == RedeliveryOutcome.Accepted).Delivery!;
        Assert.Equal(id, accepted.Id);
        Assert.Equal("Pending", accepted.State);
        Assert.Equal(10, accepted.RedeliveryCount);
        Assert.Equal(0, accepted.Attempts);
        Assert.Null(accepted.LastResult);
        Assert.Equal(accepted.UpdatedAt, accepted.NextAttemptAt);
        Assert.Equal(accepted.UpdatedAt, await db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT last_redelivery_at AS "Value" FROM webhook_deliveries
            WHERE tenant_id = {tenant} AND id = {id} AND locked_by IS NULL AND locked_until IS NULL
            """).SingleAsync());
        Assert.Equal(1, await store.ProcessDueAsync(tenant, accepted.UpdatedAt, 1, async (item, token) =>
        {
            Assert.Equal(RedeliveryOutcome.Conflict, (await Restart()).Outcome);
            Assert.Equal(new byte[] { 42 }, item.Body.ToArray());
            await CompleteAt(accepted.UpdatedAt)(item, token);
        }));
        Assert.Equal(RedeliveryOutcome.Conflict, (await Restart()).Outcome);
    }

    [Fact]
    public async Task KeysetKeepsTiesAcrossNewerInserts()
    {
        var tenant = await Tenant();
        var endpoint = Guid.NewGuid();
        const string url = "https://example.org/hook";
        await new WebhookEndpointStore(fixture.Options).AddAsync(
            WebhookEndpoint.Restore(endpoint, tenant, url, ["PaymentCaptured"], true, Now));
        Task<Guid> AddAt(DateTimeOffset at) =>
            store.EnqueueAsync(new(tenant, Guid.NewGuid().ToString("N"), url, [1], at, endpoint));
        var original = new[] { await AddAt(Now), await AddAt(Now), await AddAt(Now) };
        var service = new DeliveryManagement(new DeliveryManagementStore(fixture.Options));
        Task<DeliveryListResult> Page(string? cursor) =>
            service.ListAsync(tenant, endpoint, "Pending", cursor, 2, default);
        var first = (await Page(null)).Page!;
        Assert.NotNull(first.NextCursor);
        await AddAt(Now.AddSeconds(1));
        var second = (await Page(first.NextCursor)).Page!;
        Assert.Null(second.NextCursor);
        Assert.Equal(original.OrderDescending(), first.Items.Concat(second.Items).Select(item => item.Id));
        Assert.Empty((await service.ListAsync(tenant, endpoint, "Failed", null, 2, default)).Page!.Items);
    }
}
