using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Triway.Pay.Modules.Connect;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.Domain;
using Triway.Pay.Modules.Connect.Fake;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class PaymentAttemptPersistenceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 13, 14, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan StuckAge = TimeSpan.FromMinutes(5);

    [Theory]
    [InlineData(1200, PaymentState.Captured, PaymentState.Captured, 1)]
    [InlineData(1201, PaymentState.Declined, PaymentState.Declined, 0)]
    [InlineData(1202, PaymentState.Pending, PaymentState.Pending, 0)]
    [InlineData(1203, PaymentState.Unknown, PaymentState.Captured, 1)]
    [InlineData(1204, PaymentState.Unknown, PaymentState.Declined, 0)]
    public async Task SavesOutcomeAndNeverSubmitsTwice(long amount, PaymentState initial, PaymentState final, long effects)
    {
        var (tenant, payment) = await CreatePaymentAsync(amount);
        var provider = new ObservedProvider();
        var registry = Register(tenant, provider);
        var processor = Processor(registry);
        var otherTenant = await CreateTenantAsync();

        await processor.ProcessAsync(otherTenant, payment);
        Assert.Equal(0, provider.Submissions);
        await processor.ProcessAsync(tenant, payment);
        await processor.ProcessAsync(tenant, payment);

        Assert.Equal(initial, await ReadStateAsync(tenant, payment));
        Assert.Equal(1, provider.Submissions);

        var expectedEvents = new List<string> { "PaymentCreated", "PaymentOutcomeRecorded" };
        if (initial is PaymentState.Captured or PaymentState.Unknown)
            expectedEvents.Add(initial == PaymentState.Captured ? "PaymentCaptured" : "PaymentUnknown");

        await AssertEvidenceAsync(tenant, payment, initial, 2, expectedEvents);

        await processor.ResolveUnknownAsync(otherTenant, payment);
        Assert.Equal(0, provider.Queries);
        await processor.ResolveUnknownAsync(tenant, payment);

        Assert.Equal(final, await ReadStateAsync(tenant, payment));
        Assert.Equal(1, provider.Submissions);
        Assert.Equal(effects, provider.Fake.AppliedEffectCount);
        Assert.Equal(initial == PaymentState.Unknown ? 1 : 0, provider.Queries);

        if (initial == PaymentState.Unknown)
        {
            expectedEvents.Add("PaymentOutcomeRecorded");
            if (final == PaymentState.Captured)
                expectedEvents.Add("PaymentCaptured");
            await AssertEvidenceAsync(tenant, payment, final, 3, expectedEvents);
        }
    }

    [Fact]
    public async Task CapturePostsOneBalancedJournalAndReplayKeepsTheSameJournal()
    {
        var (tenant, payment) = await CreatePaymentAsync(1200);
        var processor = Processor(Register(tenant, new ObservedProvider()));
        await processor.ProcessAsync(tenant, payment);
        await processor.ProcessAsync(tenant, payment);
        await using var db = new PaymentsDbContext(fixture.Options);
        var entries = await db.Database.SqlQuery<CaptureEntryRow>($"""
            SELECT j.id AS "JournalId", e.account_id AS "AccountId", e.side AS "Side",
                   e.amount_minor AS "AmountMinor", e.currency AS "Currency"
            FROM payment_transitions t
            JOIN journals j ON (j.tenant_id, j.source_event_id) = (t.tenant_id, t.event_id)
            JOIN ledger_entries e ON (e.tenant_id, e.journal_id) = (j.tenant_id, j.id)
            WHERE t.tenant_id = {tenant.Value} AND t.payment_id = {payment} AND t."to" = 'Captured'
            ORDER BY e.side
            """).ToListAsync();
        Assert.Collection(entries,
            credit => Assert.Equal(new CaptureEntryRow(credit.JournalId, "SalesClearing", "Credit", 1200, "BRL"), credit),
            debit => Assert.Equal(new CaptureEntryRow(entries[0].JournalId, "PspReceivable", "Debit", 1200, "BRL"), debit));

        var posted = await db.Database.SqlQuery<Guid>($"""
            SELECT o.aggregate_id AS "Value"
            FROM outbox o JOIN payment_transitions t ON o.tenant_id = t.tenant_id
                AND o.causation_id = t.event_id::text
            WHERE t.tenant_id = {tenant.Value} AND t.payment_id = {payment} AND t."to" = 'Captured'
                AND o.type = 'JournalPosted' AND o.version = 1 AND o.aggregate_version = 1 AND o.payload = jsonb_build_object()
            """).ToListAsync();
        Assert.Equal(entries[0].JournalId, Assert.Single(posted));
        var reconciliation = new CaptureLedgerReconciliation(fixture.Options);
        Assert.Empty(await reconciliation.ListMismatchedPaymentIdsAsync(tenant));
    }

    [Fact]
    public async Task ReconciliationFindsMissingAndWrongAmountsOnlyInTheRequestedTenant()
    {
        var (tenant, payment) = await CreatePaymentAsync(1200);
        var (other, missing) = await CreatePaymentAsync(1200);
        await Processor(Register(tenant, new ObservedProvider())).ProcessAsync(tenant, payment);

        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE payments SET amount_minor = 1201 WHERE tenant_id = {tenant.Value} AND id = {payment}
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE payments SET state = 'Captured' WHERE tenant_id = {other.Value} AND id = {missing}
            """);

        var reconciliation = new CaptureLedgerReconciliation(fixture.Options);
        Assert.Equal(payment, Assert.Single(await reconciliation.ListMismatchedPaymentIdsAsync(tenant)));
        Assert.Equal(missing, Assert.Single(await reconciliation.ListMismatchedPaymentIdsAsync(other)));
    }

    [Fact]
    public async Task RecoveryCapturesConfirmedPendingAndPreservesTheEvidence()
    {
        var (tenant, payment) = await CreatePaymentAsync(1202);
        var provider = new ObservedProvider();
        var registry = Register(tenant, provider);
        await Processor(registry).ProcessAsync(tenant, payment);
        var pending = await Store().LoadAsync(tenant, payment, CancellationToken.None);
        Assert.Equal(PaymentState.Pending, pending!.Payment.State);
        Assert.True(provider.Fake.ConfirmPending(pending.Attempt!.OperationKey));

        Assert.Empty(await Processor(registry, CreatedAt + StuckAge - TimeSpan.FromSeconds(1))
            .RecoverStuckAttemptsAsync(tenant));
        Assert.Equal(0, provider.Queries);
        var results = await Processor(registry, CreatedAt + StuckAge).RecoverStuckAttemptsAsync(tenant);

        Assert.Equal(new KeyValuePair<Guid, PaymentAttemptResult>(payment, PaymentAttemptResult.Processed),
            Assert.Single(results));
        Assert.Equal(PaymentState.Captured, await ReadStateAsync(tenant, payment));
        Assert.Equal(1, provider.Queries);
        Assert.Equal(1, provider.Submissions);
        Assert.Equal(1, provider.Fake.AppliedEffectCount);
        await AssertEvidenceAsync(tenant, payment, PaymentState.Captured, 3,
            ["PaymentCreated", "PaymentOutcomeRecorded", "PaymentOutcomeRecorded", "PaymentCaptured"]);
    }

    [Fact]
    public async Task RecoveryCapturesUnknownAfterProviderTimeoutWithoutResubmitting()
    {
        var (tenant, payment) = await CreatePaymentAsync(1200);
        var provider = new ObservedProvider(afterSubmit: _ => throw new TimeoutException());
        var registry = Register(tenant, provider);
        await Processor(registry).ProcessAsync(tenant, payment);
        Assert.Equal(PaymentState.Unknown, await ReadStateAsync(tenant, payment));

        var results = await Processor(registry, CreatedAt + StuckAge).RecoverStuckAttemptsAsync(tenant);

        Assert.Equal(new KeyValuePair<Guid, PaymentAttemptResult>(payment, PaymentAttemptResult.Processed),
            Assert.Single(results));
        Assert.Equal(PaymentState.Captured, await ReadStateAsync(tenant, payment));
        Assert.Equal(1, provider.Queries);
        Assert.Equal(1, provider.Submissions);
        Assert.Equal(1, provider.Fake.AppliedEffectCount);
        await AssertEvidenceAsync(tenant, payment, PaymentState.Captured, 3,
            ["PaymentCreated", "PaymentOutcomeRecorded", "PaymentUnknown", "PaymentOutcomeRecorded", "PaymentCaptured"]);
    }

    [Theory]
    [InlineData(PaymentState.Pending, ProviderStatus.Expired, PaymentState.Expired)]
    [InlineData(PaymentState.Authorized, ProviderStatus.Cancelled, PaymentState.Cancelled)]
    public async Task RecoveryPersistsTerminalAttemptStates(PaymentState open, ProviderStatus outcome, PaymentState terminal)
    {
        var (tenant, payment) = await CreatePaymentAsync(1200);
        var store = Store();
        var snapshot = (await store.LoadAsync(tenant, payment, CancellationToken.None))!;
        var order = snapshot.Payment;
        var account = new ProviderAccount(tenant, Guid.NewGuid(), "fake", "test-reference", [ProviderCapability.Pix]);
        var attempt = new PaymentAttempt(Guid.NewGuid(), account.Id, new OperationKey("test-operation"));
        Assert.True(order.TryTransition(PaymentState.Processing, "test", "start", Guid.NewGuid()));
        Assert.True(await store.TryStartAsync(tenant, payment, attempt, order.History[^1], CancellationToken.None));
        Assert.True(order.TryTransition(open, "test", "open", Guid.NewGuid()));
        Assert.True(await store.TryRecordOutcomeAsync(tenant, payment, attempt, order.History[^1], CancellationToken.None));

        var provider = new ObservedProvider(queryResult: new(outcome, new ProviderReference("test-psp")));
        var registry = new ProviderRegistry([(account, provider)]);
        var results = await Processor(registry, CreatedAt + StuckAge).RecoverStuckAttemptsAsync(tenant);

        Assert.Equal(PaymentAttemptResult.Processed, results[payment]);
        Assert.Equal(1, provider.Queries);
        Assert.Equal(0, provider.Submissions);
        var closed = await store.LoadAsync(tenant, payment, CancellationToken.None);
        Assert.Equal(terminal, closed!.Payment.State);
        Assert.Null(closed.Attempt);
        await AssertEvidenceAsync(tenant, payment, terminal, 3,
            ["PaymentCreated", "PaymentOutcomeRecorded", "PaymentOutcomeRecorded"]);
    }

    [Fact]
    public async Task StuckListIsBoundedAndOrderedByAgeThenAttemptId()
    {
        var tenant = await CreateTenantAsync();
        var account = Guid.NewGuid();
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH candidates AS (
                SELECT i, lpad(i::text, 32, '0')::uuid AS id
                FROM generate_series(1, 52) AS i
            ), inserted AS (
                INSERT INTO payments (tenant_id, id, amount_minor, currency, state, version)
                SELECT {tenant.Value}, id, 1200, 'BRL', 'Processing', 1 FROM candidates
                RETURNING id
            )
            INSERT INTO payment_attempts
                (tenant_id, id, payment_id, provider_account_id, state, operation_key, created_at, updated_at)
            SELECT {tenant.Value}, c.id, c.id, {account}, 'Processing', c.i::text,
                {CreatedAt} + CASE WHEN c.i = 52 THEN interval '-1 second' ELSE interval '0' END,
                {CreatedAt} + CASE WHEN c.i = 52 THEN interval '-1 second' ELSE interval '0' END
            FROM candidates c JOIN inserted p ON p.id = c.id
            """);

        var ids = await Store().ListStuckPaymentIdsAsync(tenant, CreatedAt, 50, CancellationToken.None);

        Assert.Equal(50, ids.Count);
        Assert.Equal(new[] { 52 }.Concat(Enumerable.Range(1, 49)).Select(value => Guid.ParseExact($"{value:D32}", "N")),
            ids);
    }

    [Fact]
    public async Task DeferredAttemptsLeaveTheFrontOfTheQueueSoTheNextCycleReachesTheRest()
    {
        var tenant = await CreateTenantAsync();
        var account = Guid.NewGuid();
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH candidates AS (
                SELECT i, lpad(i::text, 32, '0')::uuid AS id FROM generate_series(1, 5) AS i
            ), inserted AS (
                INSERT INTO payments (tenant_id, id, amount_minor, currency, state, version)
                SELECT {tenant.Value}, id, 1200, 'BRL', 'Pending', 2 FROM candidates RETURNING id
            )
            INSERT INTO payment_attempts
                (tenant_id, id, payment_id, provider_account_id, state, operation_key, created_at, updated_at)
            SELECT {tenant.Value}, c.id, c.id, {account}, 'Pending', c.i::text, {CreatedAt}, {CreatedAt}
            FROM candidates c JOIN inserted p ON p.id = c.id
            """);
        var store = Store();

        var first = await store.ListStuckPaymentIdsAsync(tenant, CreatedAt + StuckAge, 2, CancellationToken.None);
        var later = new PaymentAttemptStore(fixture.Options, new FixedClock(CreatedAt + TimeSpan.FromMinutes(1)));
        foreach (var id in first)
            await later.DeferAsync(tenant, id, CancellationToken.None);
        var second = await store.ListStuckPaymentIdsAsync(tenant, CreatedAt + StuckAge, 2, CancellationToken.None);

        Assert.Equal(2, first.Count);
        Assert.Empty(first.Intersect(second));
    }

    [Fact]
    public async Task JournalWriteFailureRollsBackCaptureHistoryAndOutbox()
    {
        var (tenant, payment) = await CreatePaymentAsync(1200);
        var provider = new ObservedProvider();
        var store = new PaymentAttemptStore(WithInterceptor(new JournalFailure()), new FixedClock(CreatedAt));

        await Assert.ThrowsAsync<InjectedFailure>(() => Processor(Register(tenant, provider), store: store)
            .ProcessAsync(tenant, payment));

        Assert.Equal(PaymentState.Processing, await ReadStateAsync(tenant, payment));
        await AssertEvidenceAsync(tenant, payment, PaymentState.Processing, 1, ["PaymentCreated"]);
        await using var db = new PaymentsDbContext(fixture.Options);
        Assert.Equal("PaymentCreated", Assert.Single(await db.Database.SqlQuery<string>($"""
            SELECT type AS "Value" FROM outbox WHERE tenant_id = {tenant.Value}
            """).ToListAsync()));
        Assert.Equal(0L, await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM journals WHERE tenant_id = {tenant.Value}
            """).SingleAsync());
    }

    [Fact]
    public async Task CrashAfterPspResponseRollsBackOutcomeAndRecoveryQueriesTheOriginalAccount()
    {
        var (tenant, payment) = await CreatePaymentAsync(1200);
        var provider = new ObservedProvider();
        var registry = Register(tenant, provider);
        var failingStore = new PaymentAttemptStore(WithInterceptor(new OutboxFailure()), new FixedClock(CreatedAt));
        await Assert.ThrowsAsync<InjectedFailure>(() => Processor(registry, store: failingStore)
            .ProcessAsync(tenant, payment));

        Assert.Equal(1, provider.Fake.AppliedEffectCount);
        Assert.Equal(PaymentState.Processing, await ReadStateAsync(tenant, payment));
        await AssertEvidenceAsync(tenant, payment, PaymentState.Processing, 1, ["PaymentCreated"]);

        await Processor(registry, CreatedAt + StuckAge - TimeSpan.FromSeconds(1)).RecoverStuckAttemptsAsync(tenant);
        Assert.Equal(0, provider.Queries);

        var persisted = await Store().LoadAsync(tenant, payment, CancellationToken.None);
        var originalAccount = new ProviderAccount(tenant, persisted!.Attempt!.ProviderAccountId, "fake",
            "test-original", [ProviderCapability.Pix]);
        var anotherAccount = new ProviderAccount(tenant, Guid.NewGuid(), "fake",
            "test-another", [ProviderCapability.Pix]);
        var anotherProvider = new ObservedProvider();
        var registryAfterChange = new ProviderRegistry([(anotherAccount, anotherProvider), (originalAccount, provider)]);
        var otherTenant = await CreateTenantAsync();
        var recovery = Processor(registryAfterChange, CreatedAt + StuckAge);
        await recovery.RecoverStuckAttemptsAsync(otherTenant);
        Assert.Equal(0, provider.Queries);
        await recovery.RecoverStuckAttemptsAsync(tenant);
        await recovery.RecoverStuckAttemptsAsync(tenant);

        await AssertEvidenceAsync(tenant, payment, PaymentState.Captured, 2,
            ["PaymentCreated", "PaymentOutcomeRecorded", "PaymentCaptured"]);
        Assert.Equal(PaymentState.Captured, await ReadStateAsync(tenant, payment));
        Assert.Equal(1, provider.Queries);
        Assert.Equal(1, provider.Submissions);
        Assert.Equal(1, provider.Fake.AppliedEffectCount);
        Assert.Equal(0, anotherProvider.Queries);
        Assert.Equal(0, anotherProvider.Submissions);
    }

    [Fact]
    public async Task TimeoutIsVisibleAndQueryWithoutConfirmationPreservesUnknown()
    {
        var (tenant, payment) = await CreatePaymentAsync(1200);
        var provider = new ObservedProvider(isUnavailable: true);
        var processor = Processor(Register(tenant, provider));

        await processor.ProcessAsync(tenant, payment);
        await processor.ResolveUnknownAsync(tenant, payment);
        await processor.ProcessAsync(tenant, payment);

        Assert.Equal(PaymentState.Unknown, await ReadStateAsync(tenant, payment));
        await AssertEvidenceAsync(tenant, payment, PaymentState.Unknown, 2,
            ["PaymentCreated", "PaymentOutcomeRecorded", "PaymentUnknown"]);
        Assert.Equal(1, provider.Submissions);
        Assert.Equal(1, provider.Queries);
        Assert.Equal(0, provider.Fake.AppliedEffectCount);
    }

    [Fact]
    public async Task CancellationDuringSubmissionRecordsUnknownAndRecoveryDoesNotResubmit()
    {
        var (tenant, payment) = await CreatePaymentAsync(1200);
        using var cancellation = new CancellationTokenSource();
        var effectApplied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new ObservedProvider(afterSubmit: async ct =>
        {
            Assert.Equal(cancellation.Token, ct);
            effectApplied.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        });
        var processor = Processor(Register(tenant, provider));

        var processing = processor.ProcessAsync(tenant, payment, cancellation.Token);
        try
        {
            await effectApplied.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(1, provider.Fake.AppliedEffectCount);
        }
        finally
        {
            cancellation.Cancel();
        }

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => processing);
        Assert.Equal(cancellation.Token, error.CancellationToken);
        await AssertEvidenceAsync(tenant, payment, PaymentState.Unknown, 2,
            ["PaymentCreated", "PaymentOutcomeRecorded", "PaymentUnknown"]);

        await processor.ProcessAsync(tenant, payment);
        await processor.ResolveUnknownAsync(tenant, payment);

        await AssertEvidenceAsync(tenant, payment, PaymentState.Captured, 3,
            ["PaymentCreated", "PaymentOutcomeRecorded", "PaymentUnknown", "PaymentOutcomeRecorded", "PaymentCaptured"]);
        Assert.Equal(1, provider.Submissions);
        Assert.Equal(1, provider.Queries);
        Assert.Equal(1, provider.Fake.AppliedEffectCount);
    }

    [Fact]
    public async Task TwoWorkersThatReadCreatedSubmitExactlyOnceAfterTheAttemptCommits()
    {
        var (tenant, payment) = await CreatePaymentAsync(1200);
        var provider = new ObservedProvider(beforeSubmit: async (key, ct) =>
        {
            var persisted = await Store().LoadAsync(tenant, payment, ct);
            Assert.Equal(PaymentState.Processing, persisted!.Payment.State);
            Assert.Equal(key, persisted.Attempt!.OperationKey);
        });
        var registry = Register(tenant, provider);
        var options = WithInterceptor(new ConcurrentStarts());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var results = await Task.WhenAll(
            Processor(registry, store: new PaymentAttemptStore(options, new FixedClock(CreatedAt)))
                .ProcessAsync(tenant, payment, timeout.Token),
            Processor(registry, store: new PaymentAttemptStore(options, new FixedClock(CreatedAt)))
                .ProcessAsync(tenant, payment, timeout.Token));

        Assert.Contains(PaymentAttemptResult.Processed, results);
        Assert.Contains(PaymentAttemptResult.LostRace, results);
        Assert.Equal(PaymentState.Captured, await ReadStateAsync(tenant, payment));
        Assert.Equal(1, provider.Submissions);
        Assert.Equal(1, provider.Fake.AppliedEffectCount);
        await AssertEvidenceAsync(tenant, payment, PaymentState.Captured, 2,
            ["PaymentCreated", "PaymentOutcomeRecorded", "PaymentCaptured"]);
    }

    [Fact]
    public async Task DelayedPendingResultCannotOverwriteCapture()
    {
        var (tenant, payment) = await CreatePaymentAsync(1203);
        var registry = Register(tenant, new ObservedProvider());
        var processor = Processor(registry);
        await processor.ProcessAsync(tenant, payment);

        var store = Store();
        var stale = await store.LoadAsync(tenant, payment, CancellationToken.None);
        Assert.True(stale!.Payment.TryTransition(PaymentState.Pending, "psp.query", "Pending", Guid.NewGuid()));
        await processor.ResolveUnknownAsync(tenant, payment);

        Assert.False(await store.TryRecordOutcomeAsync(tenant, payment, stale.Attempt!,
            stale.Payment.History[^1], CancellationToken.None));
        Assert.Equal(PaymentState.Captured, await ReadStateAsync(tenant, payment));
        await AssertEvidenceAsync(tenant, payment, PaymentState.Captured, 3,
            ["PaymentCreated", "PaymentOutcomeRecorded", "PaymentUnknown", "PaymentOutcomeRecorded", "PaymentCaptured"]);
    }

    [Fact]
    public async Task DatabaseEnforcesOpenAttemptKeyAndTenantBoundaries()
    {
        var (tenant, firstPayment) = await CreatePaymentAsync(1203);
        await Processor(Register(tenant, new ObservedProvider())).ProcessAsync(tenant, firstPayment);
        var snapshot = await Store().LoadAsync(tenant, firstPayment, CancellationToken.None);
        var firstAttempt = snapshot!.Attempt!;
        var otherTenant = await CreateTenantAsync();
        var secondPayment = Guid.NewGuid();
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payments (tenant_id, id, amount_minor, currency, state, version)
            VALUES ({tenant.Value}, {secondPayment}, 1200, 'BRL', 'Created', 0)
            """);

        var open = await Assert.ThrowsAsync<PostgresException>(
            () => InsertAttemptAsync(tenant, firstPayment, "other-key"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, open.SqlState);
        Assert.Equal("ux_payment_attempts_open", open.ConstraintName);

        var key = await Assert.ThrowsAsync<PostgresException>(
            () => InsertAttemptAsync(tenant, secondPayment, firstAttempt.OperationKey.Value));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, key.SqlState);

        var foreign = await Assert.ThrowsAsync<PostgresException>(
            () => InsertAttemptAsync(otherTenant, firstPayment, firstAttempt.OperationKey.Value));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, foreign.SqlState);

        Task<int> InsertAttemptAsync(TenantId owner, Guid payment, string operationKey) =>
            db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO payment_attempts
                    (tenant_id, id, payment_id, provider_account_id, state, operation_key, created_at, updated_at)
                VALUES
                    ({owner.Value}, {Guid.NewGuid()}, {payment}, {firstAttempt.ProviderAccountId}, 'Processing',
                     {operationKey}, {CreatedAt}, {CreatedAt})
                """);
    }

    [Fact]
    public async Task Failed_requery_allows_same_event_to_capture_once()
    {
        var (tenant, payment) = await CreatePaymentAsync(1202);
        var provider = new ObservedProvider();
        var processor = Processor(Register(tenant, provider));
        await processor.ProcessAsync(tenant, payment);
        var attempt = (await Store().LoadAsync(tenant, payment, default))!.Attempt!;
        Assert.True(provider.Fake.ConfirmPending(attempt.OperationKey));
        var id = Guid.NewGuid();
        Task Notify(PaymentAttemptProcessor current) =>
            new ProviderUpdateHandler(new ProviderEventStore(fixture.Options), current, NullOperationalLog.Instance)
                .HandleAsync("localpsp", id, tenant, attempt.ProviderAccountId, attempt.OperationKey.Value, default);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Notify(Processor(new ProviderRegistry([]))));
        Assert.Equal(PaymentState.Pending, await ReadStateAsync(tenant, payment));
        await Notify(processor);
        await Notify(processor);
        Assert.Equal(1, provider.Queries);
        Assert.Equal(1, provider.Submissions);
        await AssertEvidenceAsync(tenant, payment, PaymentState.Captured, 3,
            ["PaymentCreated", "PaymentOutcomeRecorded", "PaymentOutcomeRecorded", "PaymentCaptured"]);
    }

    [Fact]
    public async Task Provider_event_requires_same_tenant_and_account_and_is_consumed_once()
    {
        var (tenant, payment) = await CreatePaymentAsync(1202);
        await Processor(Register(tenant, new ObservedProvider())).ProcessAsync(tenant, payment);
        var attempt = (await Store().LoadAsync(tenant, payment, default))!.Attempt!;
        var id = Guid.NewGuid();
        Task<Guid?> Accept(TenantId scope, Guid account, string provider = "localpsp") =>
            new ProviderEventStore(fixture.Options).AcceptAsync(provider, id, scope, account,
                attempt.OperationKey.Value, default);

        Assert.Null(await Accept(await CreateTenantAsync(), attempt.ProviderAccountId));
        Assert.Null(await Accept(tenant, Guid.NewGuid()));
        var results = await Task.WhenAll(Accept(tenant, attempt.ProviderAccountId), Accept(tenant, attempt.ProviderAccountId));
        Assert.Equal(payment, Assert.Single(results, value => value.HasValue));
        Assert.Null(await Accept(tenant, attempt.ProviderAccountId));
        Assert.Equal(payment, await Accept(tenant, attempt.ProviderAccountId, "other"));
        await using var db = new PaymentsDbContext(fixture.Options);
        Assert.Contains("20261215040000_AddProviderEvents", await db.Database.GetAppliedMigrationsAsync());
    }

    private PaymentAttemptProcessor Processor(ProviderRegistry registry, DateTimeOffset? now = null,
        IPaymentAttemptStore? store = null)
    {
        var clock = new FixedClock(now ?? CreatedAt);
        return new(store ?? new PaymentAttemptStore(fixture.Options, clock), registry, clock, StuckAge);
    }

    private PaymentAttemptStore Store() => new(fixture.Options, new FixedClock(CreatedAt));

    private DbContextOptions<PaymentsDbContext> WithInterceptor(DbCommandInterceptor interceptor) =>
        new DbContextOptionsBuilder<PaymentsDbContext>(fixture.Options).AddInterceptors(interceptor).Options;

    private static ProviderRegistry Register(TenantId tenant, IPaymentProvider provider)
    {
        var account = new ProviderAccount(tenant, Guid.NewGuid(), "fake", "test-reference", [ProviderCapability.Pix]);
        return new ProviderRegistry([(account, provider)]);
    }

    private async Task<PaymentState> ReadStateAsync(TenantId tenant, Guid payment) =>
        (await Store().LoadAsync(tenant, payment, CancellationToken.None))!.Payment.State;

    private async Task<(TenantId Tenant, Guid Payment)> CreatePaymentAsync(long amount)
    {
        var tenant = await CreateTenantAsync();
        var service = new PaymentIdempotencyService(fixture.Options, new(Money.Create(10_000, "BRL")),
            new FixedClock(CreatedAt), TimeSpan.FromHours(1));
        var result = await service.CreateAsync(tenant, "payments.create", "test-key", new(amount, "BRL", "pix", null));
        return (tenant, result.PaymentId!.Value);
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

    private async Task AssertEvidenceAsync(TenantId tenant, Guid payment, PaymentState state, int version,
        List<string> expectedEvents)
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        var attemptStates = await db.Database.SqlQuery<string>($"""
            SELECT state AS "Value" FROM payment_attempts WHERE tenant_id = {tenant.Value} AND payment_id = {payment}
            """).ToListAsync();
        Assert.Equal(state.ToString(), Assert.Single(attemptStates));

        var history = await db.Database.SqlQuery<HistoryRow>($"""
            SELECT version AS "Version", "to" AS "To", event_id AS "EventId"
            FROM payment_transitions WHERE tenant_id = {tenant.Value} AND payment_id = {payment}
            ORDER BY version
            """).ToListAsync();
        Assert.Equal(Enumerable.Range(1, version).Select(value => (long)value), history.Select(row => row.Version));
        Assert.Equal(state.ToString(), history[^1].To);

        var events = await db.Database.SqlQuery<EventRow>($"""
            SELECT type AS "Type", aggregate_version AS "Version", event_id AS "EventId",
                   causation_id AS "CausationId", correlation_id AS "CorrelationId"
            FROM outbox WHERE tenant_id = {tenant.Value} AND aggregate_id = {payment}
            """).ToListAsync();
        Assert.Equal(expectedEvents.Order(), events.Select(row => row.Type).Order());
        foreach (var outcome in events.Where(row => row.Type == "PaymentOutcomeRecorded"))
            Assert.Contains(history, row => row.Version == outcome.Version && row.EventId == outcome.EventId);
        foreach (var derived in events.Where(row => row.Type is "PaymentCaptured" or "PaymentUnknown"))
        {
            var cause = Assert.Single(events, row => row.Type == "PaymentOutcomeRecorded" && row.Version == derived.Version);
            Assert.Equal(cause.EventId.ToString("D"), derived.CausationId);
        }
        Assert.All(events, row => Assert.Null(row.CorrelationId));
    }

    private sealed record HistoryRow(long Version, string To, Guid EventId);
    private sealed record EventRow(string Type, long Version, Guid EventId, string? CausationId, string? CorrelationId);
    private sealed record CaptureEntryRow(Guid JournalId, string AccountId, string Side, long AmountMinor, string Currency);
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class ObservedProvider(bool isUnavailable = false,
        Func<OperationKey, CancellationToken, Task>? beforeSubmit = null, Func<CancellationToken, Task>? afterSubmit = null,
        ProviderResult? queryResult = null)
        : IPaymentProvider
    {
        private int submissions;
        private int queries;
        public FakePaymentProvider Fake { get; } = new();
        public int Submissions => Volatile.Read(ref submissions);
        public int Queries => Volatile.Read(ref queries);

        public async Task<ProviderResult> Create(OperationKey operationKey, Money amount, CancellationToken ct = default)
        {
            Interlocked.Increment(ref submissions);
            if (beforeSubmit is not null)
                await beforeSubmit(operationKey, ct);
            if (isUnavailable)
                throw new TimeoutException();

            var result = await Fake.Create(operationKey, amount, ct);
            if (afterSubmit is not null)
                await afterSubmit(ct);
            return result;
        }

        public Task<ProviderResult> Query(OperationKey operationKey, CancellationToken ct = default)
        {
            Interlocked.Increment(ref queries);
            return queryResult is { } result ? Task.FromResult(result) : Fake.Query(operationKey, ct);
        }

        public Task<ProviderResult> Query(ProviderReference reference, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<ProviderResult> Refund(OperationKey key, ProviderReference reference, Money amount,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class InjectedFailure : Exception;

    private sealed class JournalFailure : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("INSERT INTO ledger_entries", StringComparison.Ordinal))
                throw new InjectedFailure();
            return ValueTask.FromResult(result);
        }
    }

    private sealed class OutboxFailure : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("INSERT INTO outbox", StringComparison.Ordinal))
                throw new InjectedFailure();
            return ValueTask.FromResult(result);
        }
    }

    private sealed class ConcurrentStarts : DbCommandInterceptor
    {
        private readonly TaskCompletionSource bothStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int starts;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("UPDATE payments", StringComparison.Ordinal)
                && Interlocked.Increment(ref starts) <= 2)
            {
                if (Volatile.Read(ref starts) == 2)
                    bothStarted.TrySetResult();
                await bothStarted.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }
}
