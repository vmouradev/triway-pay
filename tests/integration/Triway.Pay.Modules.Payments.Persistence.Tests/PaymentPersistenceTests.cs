using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class PaymentPersistenceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Operation = "payments.create";
    private const string Key = "test-order-key";
    private static readonly CreatePaymentRequest Request = new(1200, "BRL", "pix", "pedido-01");
    private static readonly PaymentPolicy Policy = new(Money.Create(10_000, "BRL"));
    private static readonly TimeSpan Retention = TimeSpan.FromHours(1);

    [Fact]
    public async Task OverviewCountsOnlyTenantPaymentsAndSumsOnlyCapturedPerCurrency()
    {
        var tenant = await CreateTenantAsync();
        var other = await CreateTenantAsync();
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payments (tenant_id,id,amount_minor,currency,state,version) VALUES
              ({tenant.Value},gen_random_uuid(),120,'BRL','Captured',2),
              ({tenant.Value},gen_random_uuid(),345,'BRL','Captured',2),
              ({tenant.Value},gen_random_uuid(),100,'JPY','Captured',2),
              ({tenant.Value},gen_random_uuid(),555,'BRL','Pending',2),
              ({tenant.Value},gen_random_uuid(),100,'USD','Unknown',2),
              ({tenant.Value},gen_random_uuid(),700,'BRL','PartiallyRefunded',2),
              ({tenant.Value},gen_random_uuid(),800,'BRL','Refunded',2),
              ({other.Value},gen_random_uuid(),999,'BRL','Captured',2);
            """);

        var reader = new PaymentOverviewReader(new PaymentOverviewStore(fixture.Options), TimeProvider.System);
        var result = await reader.ReadAsync(tenant, default);
        Assert.Equal(7, result.Counts.Values.Sum());
        Assert.Equal(1, result.Counts[PaymentState.PartiallyRefunded]);
        Assert.Equal(1, result.Counts[PaymentState.Refunded]);
        Assert.Equal(3, result.Counts[PaymentState.Captured]);
        Assert.Equal(1, result.Counts[PaymentState.Pending]);
        Assert.Equal(1, result.Counts[PaymentState.Unknown]);
        Assert.Equal(2, result.CapturedMinor.Count);
        Assert.Equal(465, result.CapturedMinor["BRL"]);
        Assert.Equal(100, result.CapturedMinor["JPY"]);

        var isolated = await reader.ReadAsync(other, default);
        Assert.Equal(1, isolated.Counts.Values.Sum());
        Assert.Equal(999, Assert.Single(isolated.CapturedMinor).Value);
    }

    [Fact]
    public async Task OverviewFailsClosedOnUnknownStoredState()
    {
        var tenant = await CreateTenantAsync();
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payments (tenant_id,id,amount_minor,currency,state,version) VALUES
              ({tenant.Value},gen_random_uuid(),100,'BRL','Bogus',2);
            """);

        await Assert.ThrowsAsync<InvalidDataException>(() => new PaymentOverviewStore(fixture.Options).GroupAsync(tenant, default));
    }

    [Fact]
    public async Task ListingMigrationRestoresEventTimeAndRollsBackWithoutLosingPayment()
    {
        const string previous = "20261214170000_AddEndpointHealth";
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(await fixture.CreateEmptyDatabaseConnectionStringAsync(),
                postgres => postgres.SetPostgresVersion(17, 0))
            .Options;
        await using var db = new PaymentsDbContext(options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(previous);
        var tenant = new TenantId(Guid.NewGuid());
        await InsertTenantAsync(db, tenant);
        var adapter = new PaymentIdempotencyService(options, Policy, TimeProvider.System, Retention);
        var payment = await adapter.CreateAsync(tenant, Operation, Key, Request);
        var original = await db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT created_at AS "Value" FROM outbox
            WHERE tenant_id = {tenant.Value} AND aggregate_id = {payment.PaymentId} AND type = 'PaymentCreated'
            """).SingleAsync();

        await migrator.MigrateAsync();
        var store = new PaymentListStore(options);
        var row = Assert.Single(await store.ListAsync(tenant, null, null, 1, default));
        Assert.Equal(payment.PaymentId, row.Id);
        Assert.Equal(original, row.CreatedAt);
        await migrator.MigrateAsync(previous);
        Assert.NotNull(await adapter.FindAsync(tenant, row.Id));
    }

    [Fact]
    public async Task ListKeepsTenantAndExclusivePositionAcrossTiesAndNewInserts()
    {
        var tenant = await CreateTenantAsync();
        var other = await CreateTenantAsync();
        await CreateAsync(other);
        var created = await Task.WhenAll(Enumerable.Range(0, 5).Select(n =>
            Creator().CreateAsync(tenant, Operation, $"page-{n}", Request)));
        var ids = created.Select(row => row.PaymentId!.Value).OrderDescending().ToArray();
        await using var db = new PaymentsDbContext(fixture.Options);
        var time = DateTimeOffset.UnixEpoch.AddMicroseconds(123);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE payments SET created_at = {time}, state = 'Pending' WHERE tenant_id = {tenant.Value}
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE payments SET state = 'Unknown', created_at = {time.AddSeconds(1)}
            WHERE tenant_id = {tenant.Value} AND id = {ids[^1]}
            """);

        var service = new PaymentLister(new PaymentListStore(fixture.Options));
        var first = (await service.ListAsync(tenant, null, null, 2, default)).Page!;
        Assert.Equal(new[] { ids[^1], ids[0] }, first.Items.Select(row => row.Id));
        Assert.Equal(PaymentState.Unknown, first.Items[0].State);
        Assert.Equal(time, first.Items[1].CreatedAt);
        Assert.NotNull(first.NextCursor);
        await Task.WhenAll(CreateAsync(tenant), Creator().CreateAsync(tenant, Operation, "later", Request));
        var rest = (await service.ListAsync(tenant, null, first.NextCursor, 3, default)).Page!;
        Assert.Equal(ids[1..4], rest.Items.Select(row => row.Id));
        Assert.Null(rest.NextCursor);
        var pending = (await service.ListAsync(tenant, "Pending", null, null, default)).Page!;
        Assert.Equal(ids[..4], pending.Items.Select(row => row.Id));
        Assert.Equal(PaymentListResult.InvalidRequest,
            await service.ListAsync(tenant, "Pending", first.NextCursor, null, default));
        Assert.Equal(PaymentListResult.InvalidRequest,
            await service.ListAsync(other, null, first.NextCursor, null, default));
        Assert.Equal(PaymentListResult.InvalidRequest,
            await service.ListAsync(tenant, null, "malformed", null, default));
    }

    [Fact]
    public async Task TC01_ConcurrentRetriesCreateOnePaymentAndReturnItsId()
    {
        var tenant = await CreateTenantAsync();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = Enumerable.Range(0, 100).Select(async _ =>
        {
            await start.Task;
            return await CreateAsync(tenant);
        }).ToArray();

        start.SetResult();
        var results = await Task.WhenAll(calls);

        Assert.All(results, result => Assert.Equal(CreatePaymentOutcome.Succeeded, result.Outcome));
        var id = Assert.Single(results.Select(result => result.PaymentId).Distinct());
        Assert.NotNull(id);
        Assert.NotEqual(Guid.Empty, id);
        await using var db = new PaymentsDbContext(fixture.Options);
        Assert.Equal((1, 1), await CountRowsAsync(db, tenant));
        Assert.Equal(1, await CountOutboxAsync(db, tenant));
        var order = await Reader().FindAsync(tenant, id.Value);
        Assert.NotNull(order);
        Assert.Equal(id.Value, order.Id);
        Assert.Equal(tenant, order.TenantId);
        Assert.Equal(Money.Create(1200, "BRL"), order.Amount);
        Assert.Equal(PaymentState.Created, order.State);
        Assert.Equal(0, order.Version);
    }

    [Theory]
    [InlineData(1201, "BRL", "pix", "pedido-01")]
    [InlineData(1200, "BRL", "card", "pedido-01")]
    [InlineData(1200, "BRL", "pix", null)]
    [InlineData(1200, "USD", "pix", "pedido-01")]
    public async Task TC02_DifferentRequestConflictsWithoutExtraRows(
        long amount, string currency, string method, string? reference)
    {
        var tenant = await CreateTenantAsync();
        var created = await CreateAsync(tenant);
        var conflict = await Creator().CreateAsync(
            tenant, Operation, Key, new CreatePaymentRequest(amount, currency, method, reference));
        var replay = await CreateAsync(tenant);

        Assert.Equal(CreatePaymentOutcome.Conflict, conflict.Outcome);
        Assert.Null(conflict.PaymentId);
        Assert.Equal(created, replay);
        await using var db = new PaymentsDbContext(fixture.Options);
        Assert.Equal((1, 1), await CountRowsAsync(db, tenant));
        Assert.Equal(1, await CountOutboxAsync(db, tenant));
    }

    [Fact]
    public async Task TC08_SameKeyIsIndependentAndReadsCannotCrossTenants()
    {
        var tenantA = await CreateTenantAsync();
        var tenantB = await CreateTenantAsync();
        var a = await CreateAsync(tenantA);
        var b = await Creator().CreateAsync(tenantB, Operation, Key, Request with { AmountMinor = 1500 });

        Assert.Equal(CreatePaymentOutcome.Succeeded, b.Outcome);
        Assert.NotEqual(a.PaymentId, b.PaymentId);
        Assert.Null(await Reader().FindAsync(tenantB, a.PaymentId!.Value));
        Assert.Null(await Reader().FindAsync(tenantA, b.PaymentId!.Value));
        await using var db = new PaymentsDbContext(fixture.Options);
        Assert.Equal((1, 1), await CountRowsAsync(db, tenantA));
        Assert.Equal((1, 1), await CountRowsAsync(db, tenantB));

        var violation = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE idempotency_records SET response_ref = {a.PaymentId.Value}
            WHERE tenant_id = {tenantB.Value}
            """));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, violation.SqlState);
    }

    [Fact]
    public async Task DigestsUseCanonicalEncoding_OpaqueKeyAndOperationAreScoped()
    {
        var tenant = await CreateTenantAsync();
        var created = await CreateAsync(tenant);
        var otherOperation = await Creator().CreateAsync(tenant, "payments.create.other", Key, Request);
        Assert.Equal(CreatePaymentOutcome.Succeeded, otherOperation.Outcome);
        Assert.NotEqual(created.PaymentId, otherOperation.PaymentId);

        await using var db = new PaymentsDbContext(fixture.Options);
        var keyDigest = await db.Database.SqlQuery<byte[]>($"""
            SELECT key_digest AS "Value" FROM idempotency_records
            WHERE tenant_id = {tenant.Value} AND operation = {Operation}
            """).SingleAsync();
        var requestDigest = await db.Database.SqlQuery<byte[]>($"""
            SELECT request_digest AS "Value" FROM idempotency_records
            WHERE tenant_id = {tenant.Value} AND operation = {Operation}
            """).SingleAsync();
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(Key)), keyDigest);
        var canonical = Convert.FromHexString("B0040000000000000342524C03706978010970656469646F2D3031");
        Assert.Equal(SHA256.HashData(canonical), requestDigest);
    }

    [Fact]
    public async Task ReplayStillWorksAfterExpiryAndPolicyChange()
    {
        var tenant = await CreateTenantAsync();
        var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        IPaymentCreator service = new PaymentIdempotencyService(fixture.Options, Policy, new FixedClock(now), Retention);
        var created = await service.CreateAsync(tenant, Operation, Key, Request);
        var lowerPolicy = new PaymentPolicy(Money.Create(1000, "BRL"));
        IPaymentCreator later = new PaymentIdempotencyService(
            fixture.Options, lowerPolicy, new FixedClock(now.AddDays(1)), Retention);

        Assert.Equal(created, await later.CreateAsync(tenant, Operation, Key, Request));
        var conflict = await later.CreateAsync(tenant, Operation, Key, Request with { AmountMinor = 1201 });
        Assert.Equal(new CreatePaymentResult(CreatePaymentOutcome.Conflict, null), conflict);
        await using var db = new PaymentsDbContext(fixture.Options);
        var expiry = await db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT expires_at AS "Value" FROM idempotency_records
            WHERE tenant_id = {tenant.Value} AND operation = {Operation}
            """).SingleAsync();
        Assert.Equal(now + Retention, expiry);
        Assert.Equal(TimeSpan.Zero, expiry.Offset);
        Assert.Equal((1, 1), await CountRowsAsync(db, tenant));
    }

    [Fact]
    public async Task ReadRehydratesPersistedStateAndVersion()
    {
        var tenant = await CreateTenantAsync();
        var id = Guid.NewGuid();
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payments (tenant_id, id, amount_minor, currency, state, version, merchant_ref)
            VALUES ({tenant.Value}, {id}, 1200, 'BRL', 'Authorized', 2, 'pedido-01')
            """);

        var order = await Reader().FindAsync(tenant, id);
        Assert.NotNull(order);
        Assert.Equal(id, order.Id);
        Assert.Equal(PaymentState.Authorized, order.State);
        Assert.Equal(2, order.Version);
        Assert.True(order.TryTransition(PaymentState.Captured, "test", "capture", Guid.NewGuid()));
        Assert.Equal(3, order.Version);
    }

    [Fact]
    public async Task PolicyRejectionLeavesNoPaymentOrKeyReservation()
    {
        var tenant = await CreateTenantAsync();
        var rejected = await Creator().CreateAsync(tenant, Operation, Key, Request with { AmountMinor = 10_001 });
        Assert.Equal(CreatePaymentOutcome.RejectedByPolicy, rejected.Outcome);
        Assert.Null(rejected.PaymentId);
        await using var db = new PaymentsDbContext(fixture.Options);
        Assert.Equal((0, 0), await CountRowsAsync(db, tenant));
        Assert.Equal(0, await CountOutboxAsync(db, tenant));
        Assert.Equal(CreatePaymentOutcome.Succeeded, (await CreateAsync(tenant)).Outcome);
        Assert.Equal((1, 1), await CountRowsAsync(db, tenant));
        Assert.Equal(1, await CountOutboxAsync(db, tenant));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task DatabaseRejectsNonPositiveAmount(long amount)
    {
        var tenant = await CreateTenantAsync();
        await using var db = new PaymentsDbContext(fixture.Options);
        var violation = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payments (tenant_id, id, amount_minor, currency, state, version, merchant_ref)
            VALUES ({tenant.Value}, {Guid.NewGuid()}, {amount}, 'BRL', 'Created', 0, NULL)
            """));

        Assert.Equal(PostgresErrorCodes.CheckViolation, violation.SqlState);
        Assert.Equal("ck_payments_positive_amount", violation.ConstraintName);
        Assert.Equal((0, 0), await CountRowsAsync(db, tenant));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MigrationsApplyToAnEmptyDatabase(bool useIdempotentScript)
    {
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(await fixture.CreateEmptyDatabaseConnectionStringAsync(),
                postgres => postgres.SetPostgresVersion(17, 0))
            .Options;
        await using var db = new PaymentsDbContext(options);
        Assert.Empty(await db.Database.GetAppliedMigrationsAsync());
        Assert.NotEmpty(await db.Database.GetPendingMigrationsAsync());

        if (useIdempotentScript)
        {
            var script = db.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
            await db.Database.ExecuteSqlRawAsync(script);
            await db.Database.ExecuteSqlRawAsync(script);
        }
        else
        {
            await db.Database.MigrateAsync();
            await db.Database.MigrateAsync();
        }

        Assert.NotEmpty(await db.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.False(db.Database.HasPendingModelChanges());
        var tenant = new TenantId(Guid.NewGuid());
        await InsertTenantAsync(db, tenant);
        IPaymentCreator creator = new PaymentIdempotencyService(options, Policy, TimeProvider.System, Retention);
        var created = await creator.CreateAsync(tenant, Operation, Key, Request);
        Assert.Equal(CreatePaymentOutcome.Succeeded, created.Outcome);
        Assert.Equal((1, 1), await CountRowsAsync(db, tenant));
    }

    private IPaymentCreator Creator() => NewAdapter();

    private IPaymentReader Reader() => NewAdapter();

    private PaymentIdempotencyService NewAdapter() => new(fixture.Options, Policy, TimeProvider.System, Retention);

    private Task<CreatePaymentResult> CreateAsync(TenantId tenant) =>
        Creator().CreateAsync(tenant, Operation, Key, Request);

    private async Task<TenantId> CreateTenantAsync()
    {
        var tenant = new TenantId(Guid.NewGuid());
        await using var db = new PaymentsDbContext(fixture.Options);
        await InsertTenantAsync(db, tenant);
        return tenant;
    }

    private static Task<int> InsertTenantAsync(PaymentsDbContext db, TenantId tenant) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan) VALUES ({tenant.Value}, 'Active', 'test')
            """);

    private static async Task<(int Payments, int Keys)> CountRowsAsync(PaymentsDbContext db, TenantId tenant)
    {
        var payments = await db.Database.SqlQuery<int>(
            $"""SELECT count(*)::int AS "Value" FROM payments WHERE tenant_id = {tenant.Value}""").SingleAsync();
        var keys = await db.Database.SqlQuery<int>(
            $"""SELECT count(*)::int AS "Value" FROM idempotency_records WHERE tenant_id = {tenant.Value}""").SingleAsync();
        return (payments, keys);
    }

    private static Task<int> CountOutboxAsync(PaymentsDbContext db, TenantId tenant) =>
        db.Database.SqlQuery<int>(
            $"""SELECT count(*)::int AS "Value" FROM outbox WHERE tenant_id = {tenant.Value}""").SingleAsync();

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
