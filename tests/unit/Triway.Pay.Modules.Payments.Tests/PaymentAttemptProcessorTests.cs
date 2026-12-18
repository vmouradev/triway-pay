using Triway.Pay.Modules.Connect;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.Domain;
using Triway.Pay.Modules.Connect.Fake;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Tests;

public sealed class PaymentAttemptProcessorTests
{
    [Fact]
    public async Task Verified_update_only_consults_original_attempt_without_waiting_for_recovery()
    {
        var tenant = new TenantId(Guid.NewGuid());
        var payment = Guid.NewGuid();
        var provider = new FakePaymentProvider();
        var account = new ProviderAccount(tenant, Guid.NewGuid(), "fake", "test-reference", [ProviderCapability.Pix]);
        var store = new MemoryStore(tenant, payment, 1202);
        var processor = new PaymentAttemptProcessor(store, new ProviderRegistry([(account, provider)]),
            TimeProvider.System, TimeSpan.FromMinutes(1));
        await processor.ProcessAsync(tenant, payment);
        Assert.Equal(PaymentState.Pending, store.State);
        var key = store.Attempt!.OperationKey;
        Assert.True(provider.ConfirmPending(key));

        var handler = new ProviderUpdateHandler(new MatchedPayment(payment), processor, NullOperationalLog.Instance);
        Task Notify(Guid accountId, string reference) =>
            handler.HandleAsync("fake", Guid.NewGuid(), tenant, accountId, reference, default);
        await Notify(Guid.NewGuid(), key.Value);
        await Notify(account.Id, "another-operation");
        Assert.Equal(PaymentState.Pending, store.State);
        await Notify(account.Id, key.Value);
        Assert.Equal(PaymentState.Captured, store.State);
        Assert.Equal(1, store.Starts);
        Assert.Equal(1, provider.AppliedEffectCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Failed_query_releases_receipt_for_one_successful_retry(bool exception)
    {
        var (tenant, id, store, provider, processor) = Setup(_ => new(ProviderStatus.Pending, new ProviderReference("order")));
        await processor.ProcessAsync(tenant, id);
        var receipts = new MatchedPayment(id);
        var handler = new ProviderUpdateHandler(receipts, processor, NullOperationalLog.Instance);
        var eventId = Guid.NewGuid();
        Task Notify() => handler.HandleAsync("fake", eventId, tenant, store.Attempt!.ProviderAccountId,
            store.Attempt.OperationKey.Value, default);
        provider.QueryOutcome = new(ProviderStatus.Captured, new ProviderReference("order"));
        if (exception)
            store.BeforeOutcome = () => throw new TimeoutException();
        else
            store.RejectOutcomes = true;
        if (exception)
            await Assert.ThrowsAsync<TimeoutException>(Notify);
        else
            await Assert.ThrowsAsync<InvalidOperationException>(Notify);
        Assert.Empty(receipts.Accepted);
        Assert.Equal(PaymentState.Pending, store.State);
        store.RejectOutcomes = false;
        await Notify();
        await Notify();
        Assert.Equal(("fake", eventId), Assert.Single(receipts.Accepted));
        Assert.Equal(PaymentState.Captured, store.State);
        Assert.Equal(3, store.Version);
        Assert.Equal(1, provider.Submissions);
    }

    [Fact]
    public async Task Failed_release_keeps_the_original_error_and_logs_both()
    {
        var (tenant, id, store, provider, processor) = Setup(_ => new(ProviderStatus.Pending, new ProviderReference("order")));
        await processor.ProcessAsync(tenant, id);
        var receipts = new MatchedPayment(id) { FailRelease = true };
        var log = new RecordingLog();
        var handler = new ProviderUpdateHandler(receipts, processor, log);
        provider.QueryOutcome = new(ProviderStatus.Captured, new ProviderReference("order"));
        store.BeforeOutcome = () => throw new TimeoutException("query failed");

        var thrown = await Assert.ThrowsAsync<TimeoutException>(() => handler.HandleAsync("fake", Guid.NewGuid(), tenant,
            store.Attempt!.ProviderAccountId, store.Attempt.OperationKey.Value, default));

        Assert.Equal("query failed", thrown.Message);
        Assert.Equal(new[] { "payment.webhook.query_failed", "payment.webhook.release_failed" },
            log.Entries.Select(entry => entry.Name));
    }

    [Fact]
    public async Task Disconnect_during_query_leaves_pending_payment_unchanged()
    {
        var (tenant, id, store, provider, processor) = Setup(_ => new(ProviderStatus.Pending, new ProviderReference("order")));
        await processor.ProcessAsync(tenant, id);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.OnQuery = async token =>
        {
            entered.SetResult();
            await resume.Task.WaitAsync(token);
            return new(ProviderStatus.Pending, new ProviderReference("order"));
        };
        using var request = new CancellationTokenSource();
        var receipts = new MatchedPayment(id);
        var handler = new ProviderUpdateHandler(receipts, processor, NullOperationalLog.Instance);
        var delivery = handler.HandleAsync("fake", Guid.NewGuid(), tenant, store.Attempt!.ProviderAccountId,
            store.Attempt.OperationKey.Value, request.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        request.Cancel();
        resume.SetResult();
        await delivery;
        Assert.Single(receipts.Accepted);
        Assert.Equal(PaymentState.Pending, store.State);
        Assert.Equal(2, store.Version);
    }

    private sealed class MatchedPayment(Guid payment) : IProviderEventStore
    {
        public HashSet<(string, Guid)> Accepted { get; } = [];
        public bool FailRelease { get; set; }

        public Task ReleaseAsync(string provider, Guid eventId, CancellationToken ct)
        {
            if (FailRelease)
                throw new TimeoutException("database down");
            Assert.True(Accepted.Remove((provider, eventId)));
            return Task.CompletedTask;
        }

        public Task<Guid?> AcceptAsync(string provider, Guid eventId, TenantId tenant, Guid accountId,
            string operationKey, CancellationToken ct) =>
            Task.FromResult<Guid?>(Accepted.Add((provider, eventId)) ? payment : null);
    }

    [Theory]
    [InlineData(1200, PaymentState.Captured, PaymentState.Captured, 1)]
    [InlineData(1201, PaymentState.Declined, PaymentState.Declined, 0)]
    [InlineData(1202, PaymentState.Pending, PaymentState.Pending, 0)]
    [InlineData(1203, PaymentState.Unknown, PaymentState.Captured, 1)]
    [InlineData(1204, PaymentState.Unknown, PaymentState.Declined, 0)]
    public async Task RecordsOutcomeAndResolvesOnlyUnknown(long amount, PaymentState initial, PaymentState final,
        long effects)
    {
        var tenant = new TenantId(Guid.NewGuid());
        var paymentId = Guid.NewGuid();
        var account = new ProviderAccount(tenant, Guid.NewGuid(), "fake", "test-reference", [ProviderCapability.Pix]);
        var fake = new FakePaymentProvider();
        var store = new MemoryStore(tenant, paymentId, amount);
        var processor = new PaymentAttemptProcessor(store, new ProviderRegistry([(account, fake)]),
            TimeProvider.System, TimeSpan.FromMinutes(1));

        await processor.ProcessAsync(tenant, paymentId);
        Assert.Equal(initial, store.State);
        Assert.Equal(account.Id, store.Attempt!.ProviderAccountId);

        await processor.ProcessAsync(tenant, paymentId);
        await processor.ResolveUnknownAsync(tenant, paymentId);

        Assert.Equal(final, store.State);
        Assert.Equal(1, store.Starts);
        Assert.Equal(initial == PaymentState.Unknown ? 3 : 2, store.Version);
        Assert.Equal(effects, fake.AppliedEffectCount);
    }

    [Fact]
    public async Task CancellationAfterOpeningTheAttemptDoesNotSendToTheProvider()
    {
        using var cancellation = new CancellationTokenSource();
        var tenant = new TenantId(Guid.NewGuid());
        var paymentId = Guid.NewGuid();
        var account = new ProviderAccount(tenant, Guid.NewGuid(), "fake", "test-reference", [ProviderCapability.Pix]);
        var fake = new FakePaymentProvider();
        var store = new MemoryStore(tenant, paymentId, 1200, cancellation.Cancel);
        var processor = new PaymentAttemptProcessor(store, new ProviderRegistry([(account, fake)]),
            TimeProvider.System, TimeSpan.FromMinutes(1));

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => processor.ProcessAsync(tenant, paymentId, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        await processor.ProcessAsync(tenant, paymentId);

        Assert.Equal(PaymentState.Processing, store.State);
        Assert.Equal(1, store.Starts);
        Assert.Equal(1, store.Version);
        Assert.Equal(0, fake.AppliedEffectCount);
    }

    [Fact]
    public async Task AccountMustBeUnambiguousAndHavePixCapabilityForTheTenant()
    {
        var tenant = new TenantId(Guid.NewGuid());
        var paymentId = Guid.NewGuid();
        var store = new MemoryStore(tenant, paymentId, 1200);
        var foreign = new ProviderAccount(new TenantId(Guid.NewGuid()), Guid.NewGuid(), "fake",
            "test-reference", [ProviderCapability.Pix]);
        var incapable = new ProviderAccount(tenant, Guid.NewGuid(), "fake", "test-reference",
            [ProviderCapability.Refund]);
        var first = new ProviderAccount(tenant, Guid.NewGuid(), "fake", "test-reference", [ProviderCapability.Pix]);
        var second = new ProviderAccount(tenant, Guid.NewGuid(), "fake", "test-reference", [ProviderCapability.Pix]);

        await ProcessWith(new ProviderRegistry([(foreign, new FakePaymentProvider()),
            (incapable, new FakePaymentProvider())]));
        await ProcessWith(new ProviderRegistry([(first, new FakePaymentProvider()),
            (second, new FakePaymentProvider())]));

        Assert.Equal(PaymentState.Created, store.State);
        Assert.Equal(0, store.Starts);

        Task ProcessWith(ProviderRegistry registry) =>
            new PaymentAttemptProcessor(store, registry, TimeProvider.System, TimeSpan.FromMinutes(1))
                .ProcessAsync(tenant, paymentId);
    }

    [Fact]
    public async Task CaptureRetriesAgainstPendingAndKeepsProviderReference()
    {
        var (tenant, id, store, provider, processor) = Setup(
            _ => new(ProviderStatus.Captured, new ProviderReference("confirmed")));
        store.BeforeOutcome = () => store.SetPending();

        Assert.Equal(PaymentAttemptResult.Processed, await processor.ProcessAsync(tenant, id));

        Assert.Equal(PaymentState.Captured, store.State);
        Assert.Equal("confirmed", store.Attempt!.Reference!.Value.Value);
        Assert.Equal(3, store.Version);
        Assert.Equal(2, store.OutcomeWrites);
        Assert.Equal(1, provider.Submissions);
    }

    [Fact]
    public async Task ExhaustedOutcomeRetriesReportFailureAndLeaveTheAttemptRecoverable()
    {
        var (tenant, id, store, provider, processor) = Setup(
            _ => new(ProviderStatus.Captured, new ProviderReference("confirmed")));
        store.RejectOutcomes = true;

        var result = await processor.ProcessAsync(tenant, id);

        Assert.Equal(3, store.OutcomeWrites);
        Assert.Equal(PaymentAttemptResult.OutcomeNotRecorded, result);
        Assert.Equal(PaymentState.Processing, store.State);
        Assert.NotNull(store.Attempt);
        Assert.Equal(1, provider.Submissions);
    }

    [Theory]
    [InlineData(false, PaymentState.Captured)]
    [InlineData(true, PaymentState.Unknown)]
    public async Task CancellationAfterPspEffectDoesNotPreventRecording(bool isFailure, PaymentState expected)
    {
        using var cancellation = new CancellationTokenSource();
        var (tenant, id, store, provider, processor) = Setup(_ =>
        {
            cancellation.Cancel();
            if (isFailure)
                throw new TimeoutException();
            return new(ProviderStatus.Captured, new ProviderReference("confirmed"));
        });
        store.BeforeOutcome = () => store.SetPending();

        Assert.Equal(isFailure ? PaymentAttemptResult.StillUnknown : PaymentAttemptResult.Processed,
            await processor.ProcessAsync(tenant, id, cancellation.Token));

        Assert.Equal(expected, store.State);
        Assert.Equal(2, store.OutcomeWrites);
        Assert.Equal(1, provider.Submissions);
    }

    [Fact]
    public async Task UnknownRejectsAuthorizationExplicitlyAndKeepsTheOriginalAttempt()
    {
        var (tenant, id, store, provider, processor) = Setup(_ => new(ProviderStatus.Unknown, null));
        provider.QueryOutcome = new(ProviderStatus.Authorized, new ProviderReference("authorized"));
        Assert.Equal(PaymentAttemptResult.StillUnknown, await processor.ProcessAsync(tenant, id));
        var attempt = store.Attempt;

        Assert.Equal(PaymentAttemptResult.OutcomeNotRecorded, await processor.ResolveUnknownAsync(tenant, id));
        Assert.Equal(PaymentState.Unknown, store.State);
        Assert.Equal(attempt, store.Attempt);
        Assert.Equal(2, store.Version);
    }

    [Fact]
    public async Task MissingPixAccountReturnsAnExplicitRetryDecision()
    {
        var tenant = new TenantId(Guid.NewGuid());
        var id = Guid.NewGuid();
        var store = new MemoryStore(tenant, id, 1200);
        var processor = new PaymentAttemptProcessor(store, new ProviderRegistry([]),
            TimeProvider.System, TimeSpan.FromMinutes(1));

        Assert.Equal(PaymentAttemptResult.NoEligibleAccount, await processor.ProcessAsync(tenant, id));
        Assert.Equal(PaymentState.Created, store.State);
        Assert.Null(store.Attempt);
    }

    [Fact]
    public async Task Stuck_processing_replays_the_create_with_the_same_key_and_settles_the_payment()
    {
        var (tenant, id, store, provider, _) = Setup(_ => new(ProviderStatus.Captured, new ProviderReference("order")));
        var crashing = new MemoryStore(tenant, id, 1200, () => throw new TimeoutException());
        var accounts = new ProviderRegistry([(new ProviderAccount(tenant, Guid.NewGuid(), "fake", "test-reference",
            [ProviderCapability.Pix]), provider)]);
        var recovering = new PaymentAttemptProcessor(crashing, accounts, TimeProvider.System, TimeSpan.FromMinutes(1));

        await Assert.ThrowsAsync<TimeoutException>(() => recovering.ProcessAsync(tenant, id));
        Assert.Equal(PaymentState.Processing, crashing.State);
        Assert.Equal(0, provider.Submissions);

        var results = await recovering.RecoverStuckAttemptsAsync(tenant);

        Assert.Equal(PaymentAttemptResult.Processed, results[id]);
        Assert.Equal(PaymentState.Captured, crashing.State);
        Assert.Equal(1, provider.Submissions);
    }

    [Theory]
    [InlineData(ProviderStatus.Expired, PaymentState.Expired)]
    [InlineData(ProviderStatus.Cancelled, PaymentState.Cancelled)]
    public async Task Stuck_processing_closes_when_the_provider_reports_expiry_or_cancellation(ProviderStatus reported,
        PaymentState expected)
    {
        var (tenant, id, _, provider, _) = Setup(_ => new(reported, new ProviderReference("order")));
        var crashing = new MemoryStore(tenant, id, 1200, () => throw new TimeoutException());
        var accounts = new ProviderRegistry([(new ProviderAccount(tenant, Guid.NewGuid(), "fake", "test-reference",
            [ProviderCapability.Pix]), provider)]);
        var recovering = new PaymentAttemptProcessor(crashing, accounts, TimeProvider.System, TimeSpan.FromMinutes(1));
        await Assert.ThrowsAsync<TimeoutException>(() => recovering.ProcessAsync(tenant, id));

        var results = await recovering.RecoverStuckAttemptsAsync(tenant);

        Assert.Equal(PaymentAttemptResult.Processed, results[id]);
        Assert.Equal(expected, crashing.State);
    }

    private static (TenantId Tenant, Guid Id, MemoryStore Store, ScriptedProvider Provider,
        PaymentAttemptProcessor Processor) Setup(Func<CancellationToken, ProviderResult> submit)
    {
        var tenant = new TenantId(Guid.NewGuid());
        var id = Guid.NewGuid();
        var account = new ProviderAccount(tenant, Guid.NewGuid(), "fake", "test-reference", [ProviderCapability.Pix]);
        var provider = new ScriptedProvider(submit);
        var store = new MemoryStore(tenant, id, 1200);
        return (tenant, id, store, provider, new PaymentAttemptProcessor(store,
            new ProviderRegistry([(account, provider)]), TimeProvider.System, TimeSpan.FromMinutes(1)));
    }

    private sealed class ScriptedProvider(Func<CancellationToken, ProviderResult> submit) : IPaymentProvider
    {
        public int Submissions { get; private set; }
        public ProviderResult QueryOutcome { get; set; } = new(ProviderStatus.Unknown, null);

        public Task<ProviderResult> Create(OperationKey key, Money amount, CancellationToken ct = default)
        {
            Submissions++;
            return Task.FromResult(submit(ct));
        }

        public Func<CancellationToken, Task<ProviderResult>>? OnQuery { get; set; }
        public Task<ProviderResult> Query(OperationKey key, CancellationToken ct = default) =>
            OnQuery?.Invoke(ct) ?? Task.FromResult(QueryOutcome);

        public Task<ProviderResult> Query(ProviderReference reference, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ProviderResult> Refund(OperationKey key, ProviderReference reference, Money amount,
            CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class MemoryStore(TenantId tenant, Guid paymentId, long amount, Action? afterStart = null)
        : IPaymentAttemptStore
    {
        public PaymentState State { get; private set; } = PaymentState.Created;
        public long Version { get; private set; }
        public int Starts { get; private set; }
        public int OutcomeWrites { get; private set; }
        public Action? BeforeOutcome { get; set; }
        public bool RejectOutcomes { get; set; }
        public PaymentAttempt? Attempt { get; private set; }

        public void SetPending()
        {
            Assert.Equal(PaymentState.Processing, State);
            State = PaymentState.Pending;
            Version++;
        }

        public Task<PaymentAttemptSnapshot?> LoadAsync(TenantId tenantId, Guid id, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal((tenant, paymentId), (tenantId, id));
            var order = PaymentOrder.Rehydrate(id, tenant, Money.Create(amount, "BRL"), State, Version,
                TimeProvider.System);
            return Task.FromResult<PaymentAttemptSnapshot?>(new(order, Attempt));
        }

        public async Task<bool> TryStartAsync(TenantId tenantId, Guid id, PaymentAttempt attempt,
            PaymentTransition transition, CancellationToken cancellationToken)
        {
            Starts++;
            Attempt = attempt;
            var started = await Apply(tenantId, id, transition);
            afterStart?.Invoke();
            return started;
        }

        public Task<bool> TryRecordOutcomeAsync(TenantId tenantId, Guid id, PaymentAttempt attempt,
            PaymentTransition transition, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OutcomeWrites++;
            var beforeOutcome = BeforeOutcome;
            BeforeOutcome = null;
            beforeOutcome?.Invoke();
            Assert.Equal(Attempt!.OperationKey, attempt.OperationKey);
            if (RejectOutcomes || transition.Version != Version + 1)
                return Task.FromResult(false);
            Attempt = attempt;
            return Apply(tenantId, id, transition);
        }

        public Task DeferAsync(TenantId tenantId, Guid paymentId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<Guid>> ListStuckPaymentIdsAsync(TenantId tenantId, DateTimeOffset cutoffUtc, int limit,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>(State == PaymentState.Processing ? [paymentId] : []);

        private Task<bool> Apply(TenantId tenantId, Guid id, PaymentTransition transition)
        {
            Assert.Equal((tenant, paymentId, State, Version + 1),
                (tenantId, id, transition.From, transition.Version));
            State = transition.To;
            Version = transition.Version;
            return Task.FromResult(true);
        }
    }
}
