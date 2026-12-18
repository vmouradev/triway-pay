using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class OutboxBatchTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task PublishesAllDueEventsAndMarksThemDispatchedTogether()
    {
        var tenant = await CreateTenantAsync();
        await CreatePaymentsAsync(tenant, 5);
        var publisher = new InMemoryEventPublisher();

        var dispatched = await Relay(publisher).DispatchBatchAsync(tenant, 10);

        Assert.Equal(5, dispatched);
        Assert.Equal(5, publisher.Published.Count);
        Assert.Equal(0, await PendingAsync(tenant));
        Assert.Equal(0, await Relay(publisher).DispatchBatchAsync(tenant, 10));
    }

    [Fact]
    public async Task RespectsTheRequestedBatchSize()
    {
        var tenant = await CreateTenantAsync();
        await CreatePaymentsAsync(tenant, 5);
        var publisher = new InMemoryEventPublisher();

        Assert.Equal(2, await Relay(publisher).DispatchBatchAsync(tenant, 2));
        Assert.Equal(3, await PendingAsync(tenant));
        Assert.Equal(3, await Relay(publisher).DispatchBatchAsync(tenant, 10));
        Assert.Equal(0, await PendingAsync(tenant));
    }

    [Fact]
    public async Task ReturnsZeroWhenNothingIsDue()
    {
        var tenant = await CreateTenantAsync();

        Assert.Equal(0, await Relay(new InMemoryEventPublisher()).DispatchBatchAsync(tenant, 10));
    }

    [Fact]
    public async Task RejectsBatchSizesOutsideTheSupportedRange()
    {
        var tenant = await CreateTenantAsync();
        var relay = Relay(new InMemoryEventPublisher());

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => relay.DispatchBatchAsync(tenant, 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => relay.DispatchBatchAsync(tenant, OutboxRelay.MaxBatchSize + 1));
    }

    [Fact]
    public async Task FailureFallsBackToOneByOneSoOnlyThePoisonedEventIsPenalised()
    {
        var tenant = await CreateTenantAsync();
        var payments = await CreatePaymentsAsync(tenant, 3);
        var poison = payments[1];
        var publisher = new InMemoryEventPublisher
        {
            BeforeConfirm = (message, _) => message.AggregateId == poison
                ? throw new InvalidOperationException("Publisher unavailable")
                : Task.CompletedTask
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Relay(publisher).DispatchBatchAsync(tenant, 10));

        await using var db = new PaymentsDbContext(fixture.Options);
        var poisoned = await db.Database.SqlQuery<int>($"""
            SELECT attempts AS "Value" FROM outbox
            WHERE tenant_id = {tenant.Value} AND aggregate_id = {poison} AND dispatched_at IS NULL
            """).SingleAsync();
        Assert.Equal(1, poisoned);
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM outbox
            WHERE tenant_id = {tenant.Value} AND aggregate_id <> {poison} AND attempts > 0
            """).SingleAsync());
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM outbox
            WHERE tenant_id = {tenant.Value} AND aggregate_id = {poison} AND dispatched_at IS NOT NULL
            """).SingleAsync());
    }

    [Fact]
    public async Task BatchFailureLeavesNothingDispatchedWhenTheFirstEventFails()
    {
        var tenant = await CreateTenantAsync();
        await CreatePaymentsAsync(tenant, 3);
        var publisher = new InMemoryEventPublisher
        {
            BeforeConfirm = (_, _) => throw new InvalidOperationException("Publisher unavailable")
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Relay(publisher).DispatchBatchAsync(tenant, 10));

        Assert.Equal(3, await PendingAsync(tenant));
    }

    private OutboxRelay Relay(InMemoryEventPublisher publisher) =>
        new(fixture.Options, publisher, new FixedClock(CreatedAt.AddMinutes(5)));

    private async Task<List<Guid>> CreatePaymentsAsync(TenantId tenant, int count)
    {
        var service = new PaymentIdempotencyService(fixture.Options, new(Money.Create(10_000, "BRL")),
            new FixedClock(CreatedAt), TimeSpan.FromHours(1));
        var ids = new List<Guid>(count);
        for (var i = 0; i < count; i++)
        {
            var result = await service.CreateAsync(tenant, "payments.create", $"batch-{i}",
                new(1200, "BRL", "pix", "test-ref"));
            Assert.Equal(CreatePaymentOutcome.Succeeded, result.Outcome);
            ids.Add(result.PaymentId!.Value);
        }

        return ids;
    }

    private async Task<TenantId> CreateTenantAsync()
    {
        var tenant = new TenantId(Guid.NewGuid());
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan) VALUES ({tenant.Value}, 'Active', 'test')
            """);
        return tenant;
    }

    private async Task<int> PendingAsync(TenantId tenant)
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        return await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM outbox
            WHERE tenant_id = {tenant.Value} AND dispatched_at IS NULL AND dead_at IS NULL
            """).SingleAsync();
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
