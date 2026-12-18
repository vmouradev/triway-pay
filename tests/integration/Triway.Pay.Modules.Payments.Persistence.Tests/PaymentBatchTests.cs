using Microsoft.EntityFrameworkCore;
using Npgsql;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class PaymentBatchTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Operation = "payments.create";

    private PaymentIdempotencyService Service() =>
        new(fixture.Options, new(Money.Create(10_000, "BRL")), TimeProvider.System, TimeSpan.FromHours(1));

    private async Task<TenantId> TenantAsync()
    {
        var tenant = new TenantId(Guid.NewGuid());
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO tenants (id, status, plan) VALUES ({tenant.Value}, 'Active', 'test')");
        return tenant;
    }

    private static CreatePaymentRequest Request(long amount, string? reference = "ref") =>
        new(amount, "BRL", "pix", reference);

    private async Task<(long Payments, long Records, long Events)> CountsAsync(TenantId tenant)
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        return (
            await db.Database.SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM payments WHERE tenant_id = {tenant.Value}").SingleAsync(),
            await db.Database.SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM idempotency_records WHERE tenant_id = {tenant.Value}").SingleAsync(),
            await db.Database.SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM outbox WHERE tenant_id = {tenant.Value} AND type = 'PaymentCreated'").SingleAsync());
    }

    private static int[] IdPattern(IEnumerable<Guid?> ids)
    {
        var seen = new Dictionary<Guid, int>();
        return [.. ids.Select(id => id is null ? -1 : seen.TryAdd(id.Value, seen.Count) ? seen[id.Value] : seen[id.Value])];
    }

    private static readonly (string Key, long Amount, string? Reference)[] Script =
    [
        ("a", 100, "r"), ("a", 100, "r"), ("a", 200, "r"),
        ("b", 99_999, "r"), ("b", 500, "r"), ("b", 500, "r"),
        ("c", 700, null), ("c", 99_999, null), ("c", 700, ""),
        ("d", 300, "r"), ("e", 400, "r"), ("d", 300, "r"),
        ("f", 99_999, "r"), ("f", 99_999, "r")
    ];

    [Fact]
    public async Task BatchResolvesLikeTheSequentialPathAndWritesTheSameRows()
    {
        var service = Service();
        var sequentialTenant = await TenantAsync();
        var batchTenant = await TenantAsync();
        var existing = ("pre", 250L, "r");
        await service.CreateAsync(sequentialTenant, Operation, existing.Item1, Request(existing.Item2, existing.Item3));
        await service.CreateAsync(batchTenant, Operation, existing.Item1, Request(existing.Item2, existing.Item3));
        (string Key, long Amount, string? Reference)[] script =
            [.. Script, ("pre", 250, "r"), ("pre", 99_999, "r"), ("pre", 251, "r")];

        var sequential = new List<CreatePaymentResult>();
        foreach (var (key, amount, reference) in script)
            sequential.Add(await service.CreateAsync(sequentialTenant, Operation, key, Request(amount, reference)));
        var batch = await service.CreateBatchAsync(
            [.. script.Select(row => new PaymentCreation(batchTenant, Operation, row.Key, Request(row.Amount, row.Reference)))]);

        Assert.All(batch, entry => Assert.Null(entry.Failure));
        Assert.Equal(3, sequential.Select(result => result.Outcome).Distinct().Count());
        Assert.Equal(sequential.Select(result => result.Outcome), batch.Select(entry => entry.Result!.Outcome));
        Assert.Equal(IdPattern(sequential.Select(result => result.PaymentId)), IdPattern(batch.Select(entry => entry.Result!.PaymentId)));
        Assert.Equal(await CountsAsync(sequentialTenant), await CountsAsync(batchTenant));
    }

    [Fact]
    public async Task ConcurrentBatchesWithTheSameKeysCreateOnePaymentPerKey()
    {
        var service = Service();
        var tenant = await TenantAsync();
        PaymentCreation[] Creations() =>
            [.. Enumerable.Range(0, 60).Select(index => new PaymentCreation(tenant, Operation, $"k{index}", Request(100 + index)))];

        var runs = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => service.CreateBatchAsync(Creations())));

        Assert.All(runs.SelectMany(run => run), entry => Assert.Equal(CreatePaymentOutcome.Succeeded, entry.Result!.Outcome));
        for (var index = 0; index < 60; index++)
            Assert.Single(runs.Select(run => run[index].Result!.PaymentId).Distinct());
        Assert.Equal((60, 60, 60), await CountsAsync(tenant));
    }

    [Fact]
    public async Task QueuedCreatorServesConcurrentRequestsAcrossTenants()
    {
        await using var creator = new BatchingPaymentCreator(Service(), writers: 2, maxBatchSize: 40);
        var tenants = new[] { await TenantAsync(), await TenantAsync() };
        var calls = Enumerable.Range(0, 600).Select(async index =>
        {
            var unique = index % 200;
            var tenant = tenants[unique % 2];
            var result = await creator.CreateAsync(tenant, Operation, $"q{unique}", Request(100 + unique));
            return (tenant, unique, result);
        });

        var results = await Task.WhenAll(calls);

        Assert.All(results, row => Assert.Equal(CreatePaymentOutcome.Succeeded, row.result.Outcome));
        foreach (var group in results.GroupBy(row => row.unique))
            Assert.Single(group.Select(row => row.result.PaymentId).Distinct());
        var counts = await Task.WhenAll(tenants.Select(CountsAsync));
        Assert.Equal([(100, 100, 100), (100, 100, 100)], counts);
    }

    [Fact]
    public async Task QueuedCreatorRejectsDifferentRequestOnTheSameKeyAsConflict()
    {
        await using var creator = new BatchingPaymentCreator(Service(), writers: 1, maxBatchSize: 10);
        var tenant = await TenantAsync();

        var first = await creator.CreateAsync(tenant, Operation, "same", Request(100));
        var conflict = await creator.CreateAsync(tenant, Operation, "same", Request(101));

        Assert.Equal(CreatePaymentOutcome.Succeeded, first.Outcome);
        Assert.Equal(CreatePaymentOutcome.Conflict, conflict.Outcome);
        Assert.Equal((1, 1, 1), await CountsAsync(tenant));
    }

    [Fact]
    public async Task PoisonedItemFallsBackWithoutFailingTheOthers()
    {
        await using var creator = new BatchingPaymentCreator(Service(), writers: 1, maxBatchSize: 50);
        var tenant = await TenantAsync();
        var unknown = new TenantId(Guid.NewGuid());

        var good = Enumerable.Range(0, 20).Select(index => creator.CreateAsync(tenant, Operation, $"g{index}", Request(100 + index)));
        var poisoned = creator.CreateAsync(unknown, Operation, "p", Request(100));
        var outcomes = await Task.WhenAll(good);

        await Assert.ThrowsAnyAsync<Exception>(() => poisoned);
        Assert.All(outcomes, result => Assert.Equal(CreatePaymentOutcome.Succeeded, result.Outcome));
        Assert.Equal((20, 20, 20), await CountsAsync(tenant));
    }

    [Fact]
    public async Task InvalidMoneyFailsOnlyItsOwnEntry()
    {
        var service = Service();
        var tenant = await TenantAsync();

        var entries = await service.CreateBatchAsync(
        [
            new(tenant, Operation, "ok", Request(100)),
            new(tenant, Operation, "bad", new(100, "xx", "pix", null)),
            new(tenant, Operation, "neg", Request(-5))
        ]);

        Assert.Equal(CreatePaymentOutcome.Succeeded, entries[0].Result!.Outcome);
        Assert.IsAssignableFrom<ArgumentException>(entries[1].Failure);
        Assert.IsAssignableFrom<ArgumentException>(entries[2].Failure);
        Assert.Equal((1, 1, 1), await CountsAsync(tenant));
    }

    [Fact]
    public async Task EmptyBatchTouchesNothing()
    {
        var entries = await Service().CreateBatchAsync([]);

        Assert.Empty(entries);
    }
}
