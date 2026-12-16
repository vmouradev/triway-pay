using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Triway.Pay.Modules.Connect;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.Domain;
using Triway.Pay.Modules.Connect.Fake;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Ledger.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class RefundPersistenceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 5, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan StuckAge = TimeSpan.FromMinutes(5);

    [Fact]
    public async Task DispatchConfirmsOldestRequestedRefundsInOrderWithinTheLimit()
    {
        var (tenant, payment, accounts, provider) = await SetupAsync();
        var first = await RequestAsync(Processor(accounts), tenant, payment, 200, "first");
        var second = await RequestAsync(Processor(accounts, now: Now.AddSeconds(1)),
            tenant, payment, 800, "second");
        var dispatcher = Dispatcher(accounts, now: Now.AddSeconds(2));

        Assert.Equal(1, (await dispatcher.DispatchAsync(tenant, 1))[RefundProcessResult.Processed]);
        Assert.Equal(RefundState.Confirmed, await ReadRefundStateAsync(tenant, first));
        Assert.Equal(RefundState.Requested, await ReadRefundStateAsync(tenant, second));
        Assert.Equal(PaymentState.PartiallyRefunded, (await ReadPaymentAsync(tenant, payment)).State);

        Assert.Equal(1, (await dispatcher.DispatchAsync(tenant, 1))[RefundProcessResult.Processed]);
        Assert.Equal(RefundState.Confirmed, await ReadRefundStateAsync(tenant, second));
        Assert.Equal(PaymentState.Refunded, (await ReadPaymentAsync(tenant, payment)).State);
        Assert.Equal(3, provider.AppliedEffectCount);
        Assert.Equal(new[] { 200L, 800L }, await ReadRefundJournalAmountsAsync(tenant));
        Assert.Equal(new[] { 200L, 800L }, await ReadRefundJournalCreditsAsync(tenant));
        Assert.Equal(2, await CountJournalsLinkedToConfirmedRefundTransitionsAsync(tenant));
        Assert.Equal(0, await CountUnbalancedJournalsAsync(tenant));
    }

    [Fact]
    public async Task RefundReconciliationChecksConfirmedAmountsAndCurrencyWithinTheTenant()
    {
        var (tenant, payment, accounts, _) = await SetupAsync();
        var processor = Processor(accounts);
        var refund = await RequestAsync(processor, tenant, payment, 200, "confirmed");
        await RequestAsync(processor, tenant, payment, 100, "requested");
        Assert.Equal(RefundProcessResult.Processed, await processor.ProcessAsync(tenant, refund));

        var reconciliation = new CaptureLedgerReconciliation(fixture.Options);
        Assert.Empty(await reconciliation.ListMismatchedRefundIdsAsync(tenant));

        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE refunds SET amount_minor = 201 WHERE tenant_id = {tenant.Value} AND id = {refund}
            """);
        Assert.Equal(refund, Assert.Single(await reconciliation.ListMismatchedRefundIdsAsync(tenant)));

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE refunds SET amount_minor = 200, currency = 'USD' WHERE tenant_id = {tenant.Value} AND id = {refund}
            """);
        Assert.Equal(refund, Assert.Single(await reconciliation.ListMismatchedRefundIdsAsync(tenant)));
    }

    [Fact]
    public async Task RefundReconciliationSeparatesEqualPartialRefundsOfTheSamePayment()
    {
        var (tenant, payment, accounts, _) = await SetupAsync();
        var processor = Processor(accounts);
        var first = await RequestAsync(processor, tenant, payment, 100, "equal-a");
        var second = await RequestAsync(processor, tenant, payment, 100, "equal-b");
        Assert.Equal(RefundProcessResult.Processed, await processor.ProcessAsync(tenant, first));
        Assert.Equal(RefundProcessResult.Processed, await processor.ProcessAsync(tenant, second));
        var reconciliation = new CaptureLedgerReconciliation(fixture.Options);
        Assert.Empty(await reconciliation.ListMismatchedRefundIdsAsync(tenant));

        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE refunds SET amount_minor = 101 WHERE tenant_id = {tenant.Value} AND id = {second}
            """);

        Assert.Equal(second, Assert.Single(await reconciliation.ListMismatchedRefundIdsAsync(tenant)));
    }

    [Fact]
    public async Task RefundReconciliationFindsMissingJournalAndInvertedSidesOnlyForItsTenant()
    {
        var (tenant, payment, accounts, _) = await SetupAsync();
        var (other, _, _, _) = await SetupAsync();
        var refund = await RequestAsync(Processor(accounts), tenant, payment, 200, "missing");
        var eventId = Guid.NewGuid();
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE refunds SET state = 'Confirmed', version = 2 WHERE tenant_id = {tenant.Value} AND id = {refund};
            INSERT INTO refund_transitions
                (tenant_id, refund_id, version, "from", "to", source, reason, occurred_at, event_id)
            VALUES ({tenant.Value}, {refund}, 2, 'Processing', 'Confirmed', 'test', 'Captured', {Now}, {eventId})
            """);

        var reconciliation = new CaptureLedgerReconciliation(fixture.Options);
        Assert.Equal(refund, Assert.Single(await reconciliation.ListMismatchedRefundIdsAsync(tenant)));
        Assert.Empty(await reconciliation.ListMismatchedRefundIdsAsync(other));

        await using var transaction = await db.Database.BeginTransactionAsync();
        var inverted = CapturePosting.CreateJournal(tenant, Guid.NewGuid(), eventId, Amount(200), Now);
        Assert.True(await new PostgresLedgerPoster(db).TryPostAsync(inverted, default));
        await transaction.CommitAsync();
        Assert.Equal(refund, Assert.Single(await reconciliation.ListMismatchedRefundIdsAsync(tenant)));
    }

    [Fact]
    public async Task DeferMovesARefundToTheBackOfTheRequestedQueueWithoutChangingItsState()
    {
        var (tenant, payment, accounts, _) = await SetupAsync();
        var first = await RequestAsync(Processor(accounts), tenant, payment, 200, "first");
        var second = await RequestAsync(Processor(accounts, now: Now.AddSeconds(1)), tenant, payment, 300, "second");
        var store = new RefundStore(fixture.Options, new FixedClock(Now.AddSeconds(10)), TimeSpan.FromHours(1));
        Assert.Equal(first, Assert.Single(await store.ListRequestedRefundIdsAsync(tenant, 1, default)));
        var versionBefore = (await store.LoadAsync(tenant, first, default))!.Refund.Version;

        await store.DeferAsync(tenant, first, default);

        Assert.Equal(second, Assert.Single(await store.ListRequestedRefundIdsAsync(tenant, 1, default)));
        Assert.Equal(new[] { second, first }, await store.ListRequestedRefundIdsAsync(tenant, 5, default));
        var after = (await store.LoadAsync(tenant, first, default))!.Refund;
        Assert.Equal(RefundState.Requested, after.State);
        Assert.Equal(versionBefore, after.Version);
    }

    [Fact]
    public async Task DeferDoesNotTouchRefundsOfAnotherTenantOrTerminalStates()
    {
        var (tenant, payment, accounts, _) = await SetupAsync();
        var (other, otherPayment, otherAccounts, _) = await SetupAsync();
        var mine = await RequestAsync(Processor(accounts), tenant, payment, 200, "mine");
        var theirs = await RequestAsync(Processor(otherAccounts), other, otherPayment, 200, "theirs");
        var store = new RefundStore(fixture.Options, new FixedClock(Now.AddSeconds(10)), TimeSpan.FromHours(1));

        await store.DeferAsync(tenant, theirs, default); // tenant errado: nada acontece

        Assert.Equal(Now, await ReadUpdatedAtAsync(other, theirs));
        Assert.Equal(await ReadUpdatedAtAsync(tenant, mine), Now);
    }

    [Fact]
    public async Task ConcurrentDispatchersSendOnceEvenWhenBothReadTheRequestedRefund()
    {
        CountingProvider counter = null!;
        var (tenant, payment, accounts, provider) = await SetupAsync(wrap: fake => counter = new(fake));
        var refund = await RequestAsync(Processor(accounts), tenant, payment, 1000, "full");
        var options = new DbContextOptionsBuilder<PaymentsDbContext>(fixture.Options)
            .AddInterceptors(new RefundStartBarrier()).Options;

        var results = await Task.WhenAll(Dispatcher(accounts, options).DispatchAsync(tenant, 1),
            Dispatcher(accounts, options).DispatchAsync(tenant, 1));

        Assert.Equal(1, results.Sum(counts => counts.GetValueOrDefault(RefundProcessResult.Processed)));
        Assert.Equal(1, results.Sum(counts => counts.GetValueOrDefault(RefundProcessResult.LostRace)));
        Assert.Equal(1, counter.RefundCalls);
        Assert.Equal(2, provider.AppliedEffectCount);
        Assert.Equal(RefundState.Confirmed, await ReadRefundStateAsync(tenant, refund));
        Assert.Equal(1, await CountEventsAsync(tenant, "RefundConfirmed"));
    }

    [Theory]
    [InlineData(603, true)]
    [InlineData(604, false)]
    public async Task DispatchRecoversUnknownOnTheNextEligibleCycleWithoutResending(long amount, bool isConfirmed)
    {
        CountingProvider counter = null!;
        var (tenant, payment, accounts, provider) = await SetupAsync(wrap: fake => counter = new(fake));
        var processor = Processor(accounts);
        var refund = await RequestAsync(processor, tenant, payment, amount, "unknown");

        Assert.Equal(1, (await Dispatcher(accounts).DispatchAsync(tenant, 1))[RefundProcessResult.StillUnknown]);
        Assert.Equal(RefundState.Unknown, await ReadRefundStateAsync(tenant, refund));
        Assert.Equal(PaymentState.Captured, (await ReadPaymentAsync(tenant, payment)).State);
        Assert.Equal(RefundRequestOutcome.InsufficientBalance,
            (await processor.RequestAsync(tenant, payment, Amount(400), "over-limit")).Outcome);
        Assert.Equal(0, counter.QueryCalls);

        var counts = await Dispatcher(accounts, now: Now + StuckAge).DispatchAsync(tenant, 1);

        Assert.Equal(1, counts[RefundProcessResult.Processed]);
        Assert.Equal(isConfirmed ? RefundState.Confirmed : RefundState.Failed, await ReadRefundStateAsync(tenant, refund));
        Assert.Equal(isConfirmed ? PaymentState.PartiallyRefunded : PaymentState.Captured,
            (await ReadPaymentAsync(tenant, payment)).State);
        Assert.Equal(isConfirmed ? RefundRequestOutcome.InsufficientBalance : RefundRequestOutcome.Accepted,
            (await processor.RequestAsync(tenant, payment, Amount(400), "over-limit")).Outcome);
        Assert.Equal(1, counter.RefundCalls);
        Assert.Equal(1, counter.QueryCalls);
        Assert.Equal(isConfirmed ? 2 : 1, provider.AppliedEffectCount);
    }

    [Fact]
    public async Task DispatchDoesNotTouchRequestedOrStuckRefundsOfAnotherTenant()
    {
        var (tenant, payment, accounts, _) = await SetupAsync();
        var (otherTenant, otherPayment, otherAccounts, otherProvider) = await SetupAsync();
        var first = await RequestAsync(Processor(accounts), tenant, payment, 1000, "full");
        var otherProcessor = Processor(otherAccounts);
        var uncertain = await RequestAsync(otherProcessor, otherTenant, otherPayment, 603, "unknown");
        Assert.Equal(RefundProcessResult.StillUnknown, await otherProcessor.ProcessAsync(otherTenant, uncertain));
        var pending = await RequestAsync(otherProcessor, otherTenant, otherPayment, 300, "requested");

        var counts = await Dispatcher(accounts, now: Now + StuckAge).DispatchAsync(tenant, 10);

        Assert.Equal(1, counts[RefundProcessResult.Processed]);
        Assert.Single(counts);
        Assert.Equal(RefundState.Confirmed, await ReadRefundStateAsync(tenant, first));
        Assert.Equal(RefundState.Requested, await ReadRefundStateAsync(otherTenant, pending));
        Assert.Equal(RefundState.Unknown, await ReadRefundStateAsync(otherTenant, uncertain));
        Assert.Equal(2, otherProvider.AppliedEffectCount);
    }

    [Fact]
    public async Task Tc06ConcurrentReservationsCannotExceedCapture()
    {
        var (tenant, payment, accounts, _) = await SetupAsync();
        var barrier = new ReservationBarrier(12);
        var processor = Processor(accounts, new DbContextOptionsBuilder<PaymentsDbContext>(fixture.Options)
            .AddInterceptors(barrier).Options);

        var results = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(i => processor.RequestAsync(tenant, payment, Amount(240), $"key-{i}")));

        Assert.Equal(4, results.Count(result => result.Outcome == RefundRequestOutcome.Accepted));
        Assert.Equal(8, results.Count(result => result.Outcome == RefundRequestOutcome.InsufficientBalance));
        await using var db = new PaymentsDbContext(fixture.Options);
        var amounts = await db.Database.SqlQuery<long>($"""
            SELECT amount_minor AS "Value" FROM refunds
            WHERE tenant_id = {tenant.Value} AND payment_id = {payment}
            """).ToListAsync();
        Assert.Equal(4, amounts.Count);
        Assert.Equal(960, amounts.Sum());
        Assert.Equal(4, await CountEventsAsync(tenant, "RefundRequested"));
    }

    [Fact]
    public async Task PartialConfirmationsEventuallyRefundPaymentAndRecordEvidence()
    {
        var (tenant, payment, accounts, provider) = await SetupAsync();
        var processor = Processor(accounts);
        var first = await RequestAsync(processor, tenant, payment, 200, "partial");

        Assert.Equal(RefundProcessResult.Processed, await processor.ProcessAsync(tenant, first));
        var partial = await ReadPaymentAsync(tenant, payment);
        Assert.Equal(PaymentState.PartiallyRefunded, partial.State);
        var second = await RequestAsync(processor, tenant, payment, 300, "second-partial");
        var last = await RequestAsync(processor, tenant, payment, 500, "remaining");
        Assert.Equal(RefundProcessResult.Processed, await processor.ProcessAsync(tenant, second));
        Assert.Equal(partial.Version, (await ReadPaymentAsync(tenant, payment)).Version);
        Assert.Equal(RefundProcessResult.Processed, await processor.ProcessAsync(tenant, last));
        Assert.Equal(PaymentState.Refunded, (await ReadPaymentAsync(tenant, payment)).State);
        Assert.Equal(last, await RequestAsync(processor, tenant, payment, 500, "remaining"));
        Assert.Equal(4, provider.AppliedEffectCount);
        Assert.Equal(3, await CountEventsAsync(tenant, "RefundRequested"));
        Assert.Equal(3, await CountEventsAsync(tenant, "RefundConfirmed"));

        await using var db = new PaymentsDbContext(fixture.Options);
        var history = await db.Database.SqlQuery<HistoryRow>($"""
            SELECT t."to" AS "State", t.version AS "Version", t.source AS "Source", t.reason AS "Reason",
                   t.occurred_at AS "AtUtc", o.type AS "EventType"
            FROM refund_transitions t LEFT JOIN outbox o ON o.event_id = t.event_id
                AND o.tenant_id = t.tenant_id AND o.aggregate_id = t.refund_id AND o.aggregate_version = t.version
            WHERE t.tenant_id = {tenant.Value} AND t.refund_id = {last}
            ORDER BY t.version
            """).ToListAsync();
        Assert.Equal(new[] { "Requested", "Processing", "Confirmed" }, history.Select(row => row.State));
        Assert.Equal(new long[] { 0, 1, 2 }, history.Select(row => row.Version));
        Assert.Equal("RefundRequested", history[0].EventType);
        Assert.Equal("RefundConfirmed", history[2].EventType);
        Assert.All(history, row =>
        {
            Assert.False(string.IsNullOrWhiteSpace(row.Source));
            Assert.False(string.IsNullOrWhiteSpace(row.Reason));
            Assert.Equal(Now, row.AtUtc);
        });
    }

    [Theory]
    [InlineData(603, true)]
    [InlineData(604, false)]
    public async Task UnknownKeepsReservationUntilProviderConfirmsEffectOrDefinitiveFailure(
        long amount, bool isConfirmed)
    {
        var (tenant, payment, accounts, provider) = await SetupAsync();
        var processor = Processor(accounts);
        var refund = await RequestAsync(processor, tenant, payment, amount, "uncertain");

        Assert.Equal(RefundProcessResult.StillUnknown, await processor.ProcessAsync(tenant, refund));
        Assert.Equal(RefundState.Unknown, await ReadRefundStateAsync(tenant, refund));
        Assert.Equal(RefundProcessResult.AlreadyProcessed, await processor.ProcessAsync(tenant, refund));
        Assert.Equal(RefundRequestOutcome.InsufficientBalance,
            (await processor.RequestAsync(tenant, payment, Amount(400), "remaining")).Outcome);

        Assert.Equal(RefundProcessResult.Processed, await processor.ResolveUnknownAsync(tenant, refund));
        Assert.Equal(isConfirmed ? RefundState.Confirmed : RefundState.Failed, await ReadRefundStateAsync(tenant, refund));
        Assert.Equal(isConfirmed ? PaymentState.PartiallyRefunded : PaymentState.Captured,
            (await ReadPaymentAsync(tenant, payment)).State);
        Assert.Equal(isConfirmed ? RefundRequestOutcome.InsufficientBalance : RefundRequestOutcome.Accepted,
            (await processor.RequestAsync(tenant, payment, Amount(400), "remaining")).Outcome);
        Assert.Equal(isConfirmed ? 2 : 1, provider.AppliedEffectCount);
        Assert.Equal(isConfirmed ? 1 : 0, await CountEventsAsync(tenant, "RefundConfirmed"));
    }

    [Fact]
    public async Task ConcurrentConfirmationsConsolidateTheCapturedBalance()
    {
        var (tenant, payment, accounts, provider) = await SetupAsync();
        var processor = Processor(accounts);
        var first = await RequestAsync(processor, tenant, payment, 300, "first");
        var second = await RequestAsync(processor, tenant, payment, 700, "second");
        var barrier = new ReservationBarrier(2);
        var concurrent = Processor(accounts, new DbContextOptionsBuilder<PaymentsDbContext>(fixture.Options)
            .AddInterceptors(barrier).Options);

        var results = await Task.WhenAll(concurrent.ProcessAsync(tenant, first), concurrent.ProcessAsync(tenant, second));

        Assert.All(results, result => Assert.Equal(RefundProcessResult.Processed, result));
        Assert.Equal(PaymentState.Refunded, (await ReadPaymentAsync(tenant, payment)).State);
        Assert.Equal(2, await CountEventsAsync(tenant, "RefundConfirmed"));
        Assert.Equal(3, provider.AppliedEffectCount);
    }

    [Fact]
    public async Task RequestOutboxFailureRollsBackReservationAndIdempotencyKey()
    {
        var (tenant, payment, accounts, _) = await SetupAsync();
        var failingOptions = new DbContextOptionsBuilder<PaymentsDbContext>(fixture.Options)
            .AddInterceptors(new OutboxFailure()).Options;
        await Assert.ThrowsAsync<InjectedFailure>(
            () => Processor(accounts, failingOptions).RequestAsync(tenant, payment, Amount(1000), "retry"));
        Assert.Equal(0, await CountEventsAsync(tenant, "RefundRequested"));

        await RequestAsync(Processor(accounts), tenant, payment, 1000, "retry");
        Assert.Equal(1, await CountEventsAsync(tenant, "RefundRequested"));
    }

    [Fact]
    public async Task RecoveryAfterOutboxFailureQueriesExistingEffectAndCommitsOnce()
    {
        var (tenant, payment, accounts, provider) = await SetupAsync();
        var refund = await RequestAsync(Processor(accounts), tenant, payment, 1000, "full");
        var failingOptions = new DbContextOptionsBuilder<PaymentsDbContext>(fixture.Options)
            .AddInterceptors(new OutboxFailure()).Options;

        await Assert.ThrowsAsync<InjectedFailure>(() => Processor(accounts, failingOptions).ProcessAsync(tenant, refund));
        Assert.Equal(2, provider.AppliedEffectCount);
        Assert.Equal(RefundState.Processing, await ReadRefundStateAsync(tenant, refund));
        Assert.Equal(PaymentState.Captured, (await ReadPaymentAsync(tenant, payment)).State);
        Assert.Equal(0, await CountEventsAsync(tenant, "RefundConfirmed"));

        var recovery = Processor(accounts, now: Now + StuckAge);
        Assert.Equal(RefundProcessResult.Processed, (await recovery.RecoverAsync(tenant))[refund]);
        Assert.Empty(await recovery.RecoverAsync(tenant));
        Assert.Equal(RefundState.Confirmed, await ReadRefundStateAsync(tenant, refund));
        Assert.Equal(PaymentState.Refunded, (await ReadPaymentAsync(tenant, payment)).State);
        Assert.Equal(2, provider.AppliedEffectCount);
        Assert.Equal(1, await CountEventsAsync(tenant, "RefundConfirmed"));
    }

    [Fact]
    public async Task IdempotentReplayAndTenantIsolation()
    {
        var (tenant, payment, accounts, _) = await SetupAsync();
        var (otherTenant, otherPayment, otherAccounts, _) = await SetupAsync();
        var processor = Processor(accounts);
        var duplicates = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => processor.RequestAsync(tenant, payment, Amount(700), "shared")));
        Assert.All(duplicates, result => Assert.Equal(RefundRequestOutcome.Accepted, result.Outcome));
        var refund = Assert.Single(duplicates.Select(result => result.RefundId!.Value).Distinct());

        Assert.Equal(RefundRequestOutcome.Conflict,
            (await processor.RequestAsync(tenant, payment, Amount(600), "shared")).Outcome);
        Assert.Equal(RefundRequestOutcome.PaymentNotFound,
            (await processor.RequestAsync(otherTenant, payment, Amount(700), "foreign")).Outcome);
        Assert.Equal(RefundProcessResult.NotFound, await processor.ProcessAsync(otherTenant, refund));
        Assert.Equal(RefundProcessResult.NotFound, await processor.ResolveUnknownAsync(otherTenant, refund));
        Assert.Empty(await Processor(accounts, now: Now + StuckAge).RecoverAsync(otherTenant));
        await RequestAsync(Processor(otherAccounts), otherTenant, otherPayment, 700, "shared");
        Assert.Equal(1, await CountEventsAsync(tenant, "RefundRequested"));
        Assert.Equal(1, await CountEventsAsync(otherTenant, "RefundRequested"));
        await RequestAsync(processor, tenant, payment, 300, "remaining");
    }

    [Fact]
    public async Task UncapturedPaymentIsRejectedWithoutEvidenceOfReservation()
    {
        var (tenant, payment, accounts, _) = await SetupAsync(isCaptured: false);
        Assert.Equal(RefundRequestOutcome.PaymentNotEligible,
            (await Processor(accounts).RequestAsync(tenant, payment, Amount(700), "not-captured")).Outcome);
        Assert.Equal(0, await CountEventsAsync(tenant, "RefundRequested"));
    }

    private async Task<(TenantId Tenant, Guid Payment, ProviderRegistry Accounts, FakePaymentProvider Provider)>
        SetupAsync(bool isCaptured = true, Func<FakePaymentProvider, IPaymentProvider>? wrap = null)
    {
        var tenant = new TenantId(Guid.NewGuid());
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan) VALUES ({tenant.Value}, 'Active', 'test')
            """);
        var provider = new FakePaymentProvider();
        var account = new ProviderAccount(tenant, Guid.NewGuid(), "fake", "test-reference",
            [ProviderCapability.Pix, ProviderCapability.Refund]);
        var accounts = new ProviderRegistry([(account, wrap?.Invoke(provider) ?? provider)]);
        var clock = new FixedClock(Now);
        var payment = (await Payments(clock).CreateAsync(tenant, "payments.create", "payment",
            new(1000, "BRL", "pix", null))).PaymentId!.Value;
        if (isCaptured)
        {
            var capture = new PaymentAttemptProcessor(new PaymentAttemptStore(fixture.Options, clock),
                accounts, clock, StuckAge);
            Assert.Equal(PaymentAttemptResult.Processed, await capture.ProcessAsync(tenant, payment));
        }

        return (tenant, payment, accounts, provider);
    }

    private RefundProcessor Processor(ProviderRegistry accounts, DbContextOptions<PaymentsDbContext>? options = null,
        DateTimeOffset? now = null)
    {
        var clock = new FixedClock(now ?? Now);
        return new(new RefundStore(options ?? fixture.Options, clock, TimeSpan.FromHours(1)), accounts, clock, StuckAge);
    }

    private RefundDispatcher Dispatcher(ProviderRegistry accounts, DbContextOptions<PaymentsDbContext>? options = null,
        DateTimeOffset? now = null)
    {
        var clock = new FixedClock(now ?? Now);
        var store = new RefundStore(options ?? fixture.Options, clock, TimeSpan.FromHours(1));
        return new(store, new(store, accounts, clock, StuckAge));
    }

    private PaymentIdempotencyService Payments(TimeProvider clock) =>
        new(fixture.Options, new(Amount(10_000)), clock, TimeSpan.FromHours(1));

    private async Task<PaymentOrder> ReadPaymentAsync(TenantId tenant, Guid payment) =>
        (await Payments(new FixedClock(Now)).FindAsync(tenant, payment))!;

    private async Task<DateTimeOffset> ReadUpdatedAtAsync(TenantId tenant, Guid refund)
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        return await db.Database.SqlQuery<DateTimeOffset>(
            $"""SELECT updated_at AS "Value" FROM refunds WHERE tenant_id = {tenant.Value} AND id = {refund}""")
            .SingleAsync();
    }

    private async Task<RefundState> ReadRefundStateAsync(TenantId tenant, Guid refund) =>
        (await new RefundStore(fixture.Options, new FixedClock(Now), TimeSpan.FromHours(1))
            .LoadAsync(tenant, refund, CancellationToken.None))!.Refund.State;

    // Refund journals are the ones whose source event is a RefundConfirmed transition: Debit SalesClearing.
    private async Task<long[]> ReadRefundJournalAmountsAsync(TenantId tenant)
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        return (await db.Database.SqlQuery<long>($"""
            SELECT e.amount_minor AS "Value" FROM ledger_entries e
            WHERE e.tenant_id = {tenant.Value} AND e.account_id = 'SalesClearing' AND e.side = 'Debit'
            ORDER BY e.amount_minor
            """).ToListAsync()).ToArray();
    }

    private async Task<long[]> ReadRefundJournalCreditsAsync(TenantId tenant)
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        return (await db.Database.SqlQuery<long>($"""
            SELECT e.amount_minor AS "Value" FROM ledger_entries e
            WHERE e.tenant_id = {tenant.Value} AND e.account_id = 'PspReceivable' AND e.side = 'Credit'
            ORDER BY e.amount_minor
            """).ToListAsync()).ToArray();
    }

    // One journal per confirmed refund, keyed by the refund transition event.
    private async Task<long> CountJournalsLinkedToConfirmedRefundTransitionsAsync(TenantId tenant)
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        return await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM journals j
            JOIN refund_transitions t ON (t.tenant_id, t.event_id) = (j.tenant_id, j.source_event_id)
            WHERE j.tenant_id = {tenant.Value} AND t."to" = 'Confirmed'
            """).SingleAsync();
    }

    private async Task<long> CountUnbalancedJournalsAsync(TenantId tenant)
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        return await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM (
                SELECT journal_id FROM ledger_entries WHERE tenant_id = {tenant.Value} GROUP BY journal_id
                HAVING sum(CASE side WHEN 'Debit' THEN amount_minor ELSE -amount_minor END) <> 0) x
            """).SingleAsync();
    }

    private async Task<long> CountEventsAsync(TenantId tenant, string type)
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        return await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM outbox WHERE tenant_id = {tenant.Value} AND type = {type}
            """).SingleAsync();
    }

    private static Money Amount(long minor) => Money.Create(minor, "BRL");

    private static async Task<Guid> RequestAsync(RefundProcessor processor, TenantId tenant, Guid payment,
        long amount, string key)
    {
        var request = await processor.RequestAsync(tenant, payment, Amount(amount), key);
        Assert.Equal(RefundRequestOutcome.Accepted, request.Outcome);
        return request.RefundId!.Value;
    }

    private sealed record HistoryRow(string State, long Version, string Source, string Reason, DateTimeOffset AtUtc,
        string? EventType);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class InjectedFailure : Exception;

    private sealed class CountingProvider(FakePaymentProvider provider) : IPaymentProvider
    {
        private int refundCalls;
        private int queryCalls;
        public int RefundCalls => refundCalls;
        public int QueryCalls => queryCalls;

        public Task<ProviderResult> Refund(OperationKey key, ProviderReference reference, Money amount,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref refundCalls);
            return provider.Refund(key, reference, amount, ct);
        }

        public Task<ProviderResult> Query(OperationKey key, CancellationToken ct = default)
        {
            Interlocked.Increment(ref queryCalls);
            return provider.Query(key, ct);
        }

        public Task<ProviderResult> Create(OperationKey key, Money amount, CancellationToken ct = default) =>
            provider.Create(key, amount, ct);

        public Task<ProviderResult> Query(ProviderReference reference, CancellationToken ct = default) =>
            provider.Query(reference, ct);
    }

    private sealed class RefundStartBarrier : DbCommandInterceptor
    {
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int arrivals;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("UPDATE refunds", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref arrivals) == 2)
                    ready.TrySetResult();
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }
            return result;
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

    private sealed class ReservationBarrier(int participants) : DbCommandInterceptor
    {
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int arrivals;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FOR UPDATE", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref arrivals) == participants)
                    ready.TrySetResult();
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }
            return result;
        }
    }
}
