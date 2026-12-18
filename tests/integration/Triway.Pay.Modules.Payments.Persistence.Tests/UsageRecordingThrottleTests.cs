using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Audit;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class UsageRecordingThrottleTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset Start = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AllowsOnlyTheFirstAcquireInsideTheWindow()
    {
        var throttle = new UsageRecordingThrottle();
        var tenant = new TenantId(Guid.NewGuid());
        var client = Guid.NewGuid();

        Assert.True(throttle.TryAcquire(tenant, client, Start));
        Assert.False(throttle.TryAcquire(tenant, client, Start.AddMinutes(1)));
        Assert.False(throttle.TryAcquire(tenant, client, Start + UsageRecordingThrottle.Window - TimeSpan.FromTicks(1)));
        Assert.True(throttle.TryAcquire(tenant, client, Start + UsageRecordingThrottle.Window));
    }

    [Fact]
    public void ThrottlesEachClientIndependently()
    {
        var throttle = new UsageRecordingThrottle();
        var tenant = new TenantId(Guid.NewGuid());

        Assert.True(throttle.TryAcquire(tenant, Guid.NewGuid(), Start));
        Assert.True(throttle.TryAcquire(tenant, Guid.NewGuid(), Start));
        Assert.True(throttle.TryAcquire(new TenantId(Guid.NewGuid()), Guid.NewGuid(), Start));
    }

    [Fact]
    public void GrantsExactlyOneAcquireUnderConcurrency()
    {
        var throttle = new UsageRecordingThrottle();
        var tenant = new TenantId(Guid.NewGuid());
        var client = Guid.NewGuid();

        var granted = 0;
        Parallel.For(0, 256, _ =>
        {
            if (throttle.TryAcquire(tenant, client, Start))
                Interlocked.Increment(ref granted);
        });

        Assert.Equal(1, granted);
    }

    [Fact]
    public async Task StoreWritesLastUsedAtOnlyOncePerWindow()
    {
        var tenant = new TenantId(Guid.NewGuid());
        var client = Guid.NewGuid();
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO tenants (id, status, plan) VALUES ({tenant.Value}, 'Active', 'test')");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO api_clients (tenant_id, client_id, key_hash, scopes, created_at)
            VALUES ({tenant.Value}, {client}, {new byte[32]}, {new[] { Scopes.PaymentsRead }}, {Start})
            """);
        var store = new ApiCredentialStore(fixture.Options, new DevelopmentCommitmentKey());

        await store.RecordUseAsync(tenant, client, Start, default);
        Assert.Equal(Start, await LastUsedAsync(db, tenant, client));

        await store.RecordUseAsync(tenant, client, Start.AddMinutes(1), default);
        Assert.Equal(Start, await LastUsedAsync(db, tenant, client));

        var afterWindow = Start + UsageRecordingThrottle.Window + TimeSpan.FromSeconds(1);
        await store.RecordUseAsync(tenant, client, afterWindow, default);
        Assert.Equal(afterWindow, await LastUsedAsync(db, tenant, client));
    }

    private static Task<DateTimeOffset?> LastUsedAsync(PaymentsDbContext db, TenantId tenant, Guid client) =>
        db.Database.SqlQuery<DateTimeOffset?>($"""
            SELECT last_used_at AS "Value" FROM api_clients
            WHERE tenant_id = {tenant.Value} AND client_id = {client}
            """).SingleAsync();
}
