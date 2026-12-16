using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class MessagingPersistenceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);
    private const string Consumer = "payment-worker";

    [Fact]
    public async Task OutboxInsertFailureRollsBackPaymentAndKey()
    {
        var tenant = await CreateTenantAsync();
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE outbox ADD CONSTRAINT test_reject_insert CHECK (false) NOT VALID
            """);

        try
        {
            var failure = await Assert.ThrowsAsync<PostgresException>(() => CreatePaymentAsync(tenant, "rollback"));
            Assert.Equal("test_reject_insert", failure.ConstraintName);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE outbox DROP CONSTRAINT test_reject_insert");
        }

        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM payments WHERE tenant_id = {tenant.Value}
            """).SingleAsync());
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM idempotency_records WHERE tenant_id = {tenant.Value}
            """).SingleAsync());
        Assert.Null(await Relay(new InMemoryEventPublisher()).GetOldestPendingAgeAsync(tenant));

        await CreatePaymentAsync(tenant, "rollback");
        Assert.True(await Relay(new InMemoryEventPublisher()).DispatchNextAsync(tenant));
    }

    [Fact]
    public async Task PublisherFailureKeepsPaymentCreatedPendingAndLagTracksOldestForTenant()
    {
        var tenant = await CreateTenantAsync();
        var otherTenant = await CreateTenantAsync();
        await CreatePaymentAsync(otherTenant, "older", CreatedAt.AddHours(-1));
        var paymentId = await CreatePaymentAsync(tenant, "first");
        var secondPayment = await CreatePaymentAsync(tenant, "second", CreatedAt.AddMinutes(1));
        var publisher = new InMemoryEventPublisher
        {
            BeforeConfirm = (message, _) => message.AggregateId == paymentId
                ? throw new InvalidOperationException("Publisher unavailable")
                : Task.CompletedTask
        };
        var relay = Relay(publisher);

        await Assert.ThrowsAsync<InvalidOperationException>(() => relay.DispatchNextAsync(tenant));
        Assert.Empty(publisher.Published);
        Assert.Equal(TimeSpan.FromMinutes(5), await relay.GetOldestPendingAgeAsync(tenant));

        Assert.True(await relay.DispatchNextAsync(tenant));
        Assert.Equal(secondPayment, Assert.Single(publisher.Published).AggregateId);
        Assert.Equal(TimeSpan.FromMinutes(5), await relay.GetOldestPendingAgeAsync(tenant));
        Assert.False(await relay.DispatchNextAsync(tenant));

        publisher.BeforeConfirm = null;
        var retry = new OutboxRelay(fixture.Options, publisher, new FixedClock(CreatedAt.AddMinutes(6)));
        Assert.True(await retry.DispatchNextAsync(tenant));
        var message = publisher.Published.Last();
        Assert.NotEqual(Guid.Empty, message.EventId);
        Assert.Equal("PaymentCreated", message.Type);
        Assert.Equal(1, message.SchemaVersion);
        Assert.Equal(tenant.Value, message.TenantId);
        Assert.Equal(paymentId, message.AggregateId);
        Assert.Equal(0, message.AggregateVersion);
        Assert.Equal(CreatedAt, message.OccurredAtUtc);
        Assert.Equal("{}", message.Payload);
        Assert.Equal(2, publisher.Published.Count);
        Assert.False(await relay.DispatchNextAsync(tenant));
        Assert.Null(await relay.GetOldestPendingAgeAsync(tenant));
        Assert.Equal(TimeSpan.FromMinutes(65), await relay.GetOldestPendingAgeAsync(otherTenant));
    }

    [Fact]
    public async Task RetryIsDueAtDeadlineAndQuarantineIsTenantScoped()
    {
        var tenant = await CreateTenantAsync();
        var other = await CreateTenantAsync();
        await CreatePaymentAsync(tenant, "poison");
        await CreatePaymentAsync(other, "healthy");
        var failure = new OperationCanceledException("publisher timeout");
        var publisher = new InMemoryEventPublisher
        {
            BeforeConfirm = (message, _) => message.TenantId == tenant.Value ? throw failure : Task.CompletedTask
        };
        OutboxRelay At(int seconds) => new(fixture.Options, publisher,
            new FixedClock(CreatedAt.AddSeconds(seconds)), new OutboxRetryPolicy(() => 1, 2));

        Assert.Same(failure, await Assert.ThrowsAsync<OperationCanceledException>(() => At(0).DispatchNextAsync(tenant)));
        Assert.False(await At(29).DispatchNextAsync(tenant));
        Assert.Equal(0, await At(29).CountDeadAsync(tenant));
        Assert.Equal(TimeSpan.FromSeconds(29), await At(29).GetOldestPendingAgeAsync(tenant));
        Assert.Same(failure, await Assert.ThrowsAsync<OperationCanceledException>(() => At(30).DispatchNextAsync(tenant)));
        Assert.Equal(1, await At(30).CountDeadAsync(tenant));
        Assert.Equal(0, await At(30).CountDeadAsync(other));
        Assert.Null(await At(30).GetOldestPendingAgeAsync(tenant));
        Assert.False(await At(86400).DispatchNextAsync(tenant));
        Assert.True(await At(30).DispatchNextAsync(other));
        Assert.Equal(other.Value, Assert.Single(publisher.Published).TenantId);

        await using var db = new PaymentsDbContext(fixture.Options);
        Assert.True(await db.Database.SqlQuery<bool>($"""
            SELECT attempts = 2 AND last_error_type = 'OperationCanceledException'
                AND dead_at = {CreatedAt.AddSeconds(30)} AND next_attempt_at = dead_at
                AND dispatched_at IS NULL AS "Value" FROM outbox WHERE tenant_id = {tenant.Value}
            """).SingleAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyCallerCancellationSkipsFailureRecording(bool callerCancellation)
    {
        var tenant = await CreateTenantAsync();
        await CreatePaymentAsync(tenant, "cancel");
        using var source = new CancellationTokenSource();
        var publisher = new InMemoryEventPublisher
        {
            BeforeConfirm = (_, token) =>
            {
                source.Cancel();
                if (callerCancellation)
                    token.ThrowIfCancellationRequested();
                throw new InvalidOperationException();
            }
        };
        var relay = Relay(publisher);
        if (callerCancellation)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => relay.DispatchNextAsync(tenant, source.Token));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => relay.DispatchNextAsync(tenant, source.Token));

        await using var db = new PaymentsDbContext(fixture.Options);
        Assert.Equal(callerCancellation ? 0 : 1, await db.Database.SqlQuery<int>($"""
            SELECT attempts AS "Value" FROM outbox WHERE tenant_id = {tenant.Value}
            """).SingleAsync());
        publisher.BeforeConfirm = null;
        Assert.Equal(callerCancellation, await relay.DispatchNextAsync(tenant));
    }

    [Fact]
    public async Task MigrationPreservesExistingPendingAndDispatchedEvents()
    {
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(await fixture.CreateEmptyDatabaseConnectionStringAsync()).Options;
        await using var db = new PaymentsDbContext(options);
        await db.GetService<IMigrator>().MigrateAsync("20261214070000_AddWebhookDeliveries");
        var tenant = await CreateTenantAsync(options);
        var pending = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO outbox (event_id, tenant_id, type, version, aggregate_id, aggregate_version,
                                payload, created_at, dispatched_at)
            VALUES ({pending}, {tenant.Value}, 'PaymentCreated', 1, gen_random_uuid(), 0,
                    jsonb_build_object(), {CreatedAt}, NULL),
                   (gen_random_uuid(), {tenant.Value}, 'PaymentCreated', 1, gen_random_uuid(), 0,
                    jsonb_build_object(), {CreatedAt}, {CreatedAt})
            """);
        await db.Database.MigrateAsync();
        Assert.Equal(2, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM outbox WHERE tenant_id = {tenant.Value}
                AND attempts = 0 AND dead_at IS NULL AND last_error_type IS NULL
            """).SingleAsync());
        var publisher = new InMemoryEventPublisher();
        var relay = new OutboxRelay(options, publisher, TimeProvider.System);
        Assert.True(await relay.DispatchNextAsync(tenant));
        Assert.Equal(pending, Assert.Single(publisher.Published).EventId);
        Assert.False(await relay.DispatchNextAsync(tenant));
    }

    [Fact]
    public async Task FailureCannotQuarantineAnEventDispatchedBetweenTransactions()
    {
        var tenant = await CreateTenantAsync();
        await CreatePaymentAsync(tenant, "race");
        var winner = new InMemoryEventPublisher();
        var options = new DbContextOptionsBuilder<PaymentsDbContext>(fixture.Options)
            .AddInterceptors(new AfterRollback(async () => Assert.True(await Relay(winner).DispatchNextAsync(tenant))))
            .Options;
        var publisher = new InMemoryEventPublisher { BeforeConfirm = (_, _) => throw new InvalidOperationException() };
        var relay = new OutboxRelay(options, publisher, new FixedClock(CreatedAt), new OutboxRetryPolicy(maxAttempts: 1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => relay.DispatchNextAsync(tenant));
        Assert.Single(winner.Published);
        Assert.Equal(0, await relay.CountDeadAsync(tenant));
        Assert.Null(await relay.GetOldestPendingAgeAsync(tenant));
    }

    [Fact]
    public async Task DatabaseFailureWhileRecordingTheFailureDoesNotHideThePublisherException()
    {
        var tenant = await CreateTenantAsync();
        await CreatePaymentAsync(tenant, "db-down");
        var options = new DbContextOptionsBuilder<PaymentsDbContext>(fixture.Options)
            .AddInterceptors(new AfterRollback(() => throw new IOException("database unavailable")))
            .Options;
        var original = new InvalidOperationException("publisher failure");
        var publisher = new InMemoryEventPublisher { BeforeConfirm = (_, _) => throw original };
        var relay = new OutboxRelay(options, publisher, new FixedClock(CreatedAt));

        Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() => relay.DispatchNextAsync(tenant)));
    }

    private sealed class AfterRollback(Func<Task> publish) : DbTransactionInterceptor
    {
        public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) => publish();
    }

    [Fact]
    public async Task TC04_DuplicateDeliveryHasOneLocalEffectPerConsumer()
    {
        var publisher = new InMemoryEventPublisher();
        var (tenant, message) = await PublishPaymentAsync(publisher);
        await publisher.PublishAsync(message, CancellationToken.None);
        await using var db = new PaymentsDbContext(fixture.Options);
        await CreateEffectsTableAsync(db);
        var inbox = new InboxProcessor(fixture.Options, TimeProvider.System);

        Assert.Equal(2, publisher.Published.Count);
        var results = await Task.WhenAll(publisher.Published.Select(delivery =>
            inbox.ProcessAsync(tenant, Consumer, delivery, context => new TestHandler(context))));
        Assert.Single(results, result => result);
        Assert.Equal(1, await EffectCountAsync(db, message));
        Assert.True(await inbox.ProcessAsync(tenant, "projection", message, context => new TestHandler(context)));
        Assert.Equal(2, await EffectCountAsync(db, message));

        var otherTenant = await CreateTenantAsync();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            inbox.ProcessAsync(otherTenant, Consumer, message, context => new TestHandler(context)));
        Assert.Equal(2, await EffectCountAsync(db, message));
    }

    [Fact]
    public async Task InboxRollsBackReceiptAndLocalEffectWhenHandlerFails()
    {
        var (tenant, message) = await PublishPaymentAsync(new InMemoryEventPublisher());
        await using var db = new PaymentsDbContext(fixture.Options);
        await CreateEffectsTableAsync(db);
        var inbox = new InboxProcessor(fixture.Options, TimeProvider.System);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            inbox.ProcessAsync(tenant, Consumer, message, context => new TestHandler(context, fail: true)));
        Assert.Equal(0, await EffectCountAsync(db, message));
        Assert.True(await inbox.ProcessAsync(tenant, Consumer, message, context => new TestHandler(context)));
        Assert.Equal(1, await EffectCountAsync(db, message));
    }

    [Fact]
    public async Task FailureAfterConfirmationRedeliversSameEventAndInboxDeduplicates()
    {
        var tenant = await CreateTenantAsync();
        await CreatePaymentAsync(tenant, "crash");
        var publisher = new InMemoryEventPublisher();
        await using var db = new PaymentsDbContext(fixture.Options);
        await CreateEffectsTableAsync(db);
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE outbox ADD CONSTRAINT test_reject_dispatch
            CHECK (dispatched_at IS NULL) NOT VALID
            """);

        var relay = Relay(publisher);
        try
        {
            var failure = await Assert.ThrowsAsync<PostgresException>(() => relay.DispatchNextAsync(tenant));
            Assert.Equal("test_reject_dispatch", failure.ConstraintName);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE outbox DROP CONSTRAINT test_reject_dispatch");
        }

        var firstDelivery = Assert.Single(publisher.Published);
        Assert.Equal(TimeSpan.FromMinutes(5), await relay.GetOldestPendingAgeAsync(tenant));
        var inbox = new InboxProcessor(fixture.Options, TimeProvider.System);
        Assert.True(await inbox.ProcessAsync(tenant, Consumer, firstDelivery, context => new TestHandler(context)));

        Assert.True(await Relay(publisher).DispatchNextAsync(tenant));
        Assert.Equal(new[] { firstDelivery, firstDelivery }, publisher.Published.ToArray());
        Assert.False(await inbox.ProcessAsync(tenant, Consumer, publisher.Published.Last(),
            context => new TestHandler(context)));
        Assert.Equal(1, await EffectCountAsync(db, firstDelivery));
        Assert.Null(await relay.GetOldestPendingAgeAsync(tenant));
    }

    [Fact]
    public async Task ConcurrentRelaysSkipTheLockedEventAndPublishEachEventOnce()
    {
        var tenant = await CreateTenantAsync();
        var firstPayment = await CreatePaymentAsync(tenant, "first");
        var secondPayment = await CreatePaymentAsync(tenant, "second", CreatedAt.AddMinutes(1));
        var publishing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirm = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var publisher = new InMemoryEventPublisher
        {
            BeforeConfirm = async (message, ct) =>
            {
                if (message.AggregateId == firstPayment)
                {
                    publishing.SetResult();
                    await confirm.Task.WaitAsync(ct);
                }
            }
        };
        using var timeout = new CancellationTokenSource(TestTimeout);
        var first = Relay(publisher).DispatchNextAsync(tenant, timeout.Token);
        try
        {
            await publishing.Task.WaitAsync(timeout.Token);
            Assert.True(await Relay(publisher).DispatchNextAsync(tenant, timeout.Token));
            Assert.Equal(secondPayment, Assert.Single(publisher.Published).AggregateId);
            Assert.False(await Relay(publisher).DispatchNextAsync(tenant, timeout.Token));
        }
        finally
        {
            confirm.TrySetResult();
            Assert.True(await first);
        }

        Assert.Equal(new[] { secondPayment, firstPayment },
            publisher.Published.Select(message => message.AggregateId));
        Assert.Null(await Relay(publisher).GetOldestPendingAgeAsync(tenant));
    }

    [Fact]
    public async Task MigrationUpgradesExistingPaymentsWithoutCreatingHistoricalEvents()
    {
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(await fixture.CreateEmptyDatabaseConnectionStringAsync(),
                postgres => postgres.SetPostgresVersion(17, 0))
            .Options;
        await using var db = new PaymentsDbContext(options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261213223706_InitialPaymentsPersistence");
        var tenant = await CreateTenantAsync(options);
        var paymentId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payments (tenant_id, id, amount_minor, currency, state, version)
            VALUES ({tenant.Value}, {paymentId}, 1200, 'BRL', 'Created', 0)
            """);

        await db.Database.MigrateAsync();
        var creator = new PaymentIdempotencyService(options, new(Money.Create(10_000, "BRL")),
            new FixedClock(CreatedAt), TimeSpan.FromHours(1));
        Assert.NotNull(await creator.FindAsync(tenant, paymentId));
        var relay = new OutboxRelay(options, new InMemoryEventPublisher(), new FixedClock(CreatedAt));
        Assert.False(await relay.DispatchNextAsync(tenant));
    }

    private async Task<(TenantId Tenant, IntegrationEvent Message)> PublishPaymentAsync(InMemoryEventPublisher publisher)
    {
        var tenant = await CreateTenantAsync();
        await CreatePaymentAsync(tenant, "publish");
        Assert.True(await Relay(publisher).DispatchNextAsync(tenant));
        return (tenant, Assert.Single(publisher.Published));
    }

    private OutboxRelay Relay(IEventPublisher publisher) =>
        new(fixture.Options, publisher, new FixedClock(CreatedAt.AddMinutes(5)));

    private async Task<Guid> CreatePaymentAsync(TenantId tenant, string key, DateTimeOffset? time = null)
    {
        var service = new PaymentIdempotencyService(fixture.Options, new(Money.Create(10_000, "BRL")),
            new FixedClock(time ?? CreatedAt), TimeSpan.FromHours(1));
        var result = await service.CreateAsync(tenant, "payments.create", key, new(1200, "BRL", "pix", "test-ref"));
        Assert.Equal(CreatePaymentOutcome.Succeeded, result.Outcome);
        return result.PaymentId!.Value;
    }

    private async Task<TenantId> CreateTenantAsync(DbContextOptions<PaymentsDbContext>? options = null)
    {
        var tenant = new TenantId(Guid.NewGuid());
        await using var db = new PaymentsDbContext(options ?? fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan) VALUES ({tenant.Value}, 'Active', 'test')
            """);
        return tenant;
    }

    private static Task<int> CreateEffectsTableAsync(PaymentsDbContext db) =>
        db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS test_effects (event_id uuid NOT NULL)");

    private static Task<int> EffectCountAsync(PaymentsDbContext db, IntegrationEvent message) =>
        db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM test_effects WHERE event_id = {message.EventId}
            """).SingleAsync();

    private sealed class TestHandler(PaymentsDbContext db, bool fail = false) : IEventHandler
    {
        public async Task HandleAsync(IntegrationEvent message, CancellationToken cancellationToken)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO test_effects (event_id) VALUES ({message.EventId})
                """, cancellationToken);
            if (fail)
                throw new InvalidOperationException("Effect failed");
        }
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
