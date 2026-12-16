using System.Diagnostics;
using System.Diagnostics.Metrics;
using Triway.Pay.Modules.Connect;
using Triway.Pay.Modules.Connect.Contracts;
using Triway.Pay.Modules.Connect.Domain;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Tests;

public sealed class RefundProcessorTests
{
    [Fact]
    public async Task SubmitPersistsAttemptBeforeProviderAndRetriesOutcomeWithSameEvidence()
    {
        using var caller = new CancellationTokenSource();
        var (store, provider, processor) = Setup();
        store.OnFirstOutcome = () =>
        {
            store.MoveToUnknown();
            return false;
        };
        provider.Submit = (key, reference, amount, token) =>
        {
            Assert.Equal(RefundState.Processing, store.State);
            Assert.Equal(store.OperationKey, key);
            Assert.Equal(new ProviderReference("capture"), reference);
            Assert.Equal(store.Amount, amount);
            Assert.Equal(caller.Token, token);
            caller.Cancel();
            return new(ProviderStatus.Captured, new("refund"));
        };

        Assert.Equal(RefundProcessResult.Processed, await processor.ProcessAsync(store.Tenant, store.Id, caller.Token));
        Assert.Equal(RefundState.Confirmed, store.State);
        Assert.Equal("refund", store.Reference?.Value);
        Assert.Equal(1, provider.Submissions);
        Assert.Equal(2, store.OutcomeWrites);
    }

    [Theory]
    [InlineData(ProviderStatus.Expired)]
    [InlineData(ProviderStatus.Cancelled)]
    public async Task ProviderTerminalNonExecutionFailsTheRefundAndReleasesTheReservation(ProviderStatus status)
    {
        var (store, provider, processor) = Setup();
        provider.Submit = (_, _, _, _) => throw new TimeoutException("opaque provider message");
        provider.Consult = _ => new(status, new("refund"));

        Assert.Equal(RefundProcessResult.StillUnknown, await processor.ProcessAsync(store.Tenant, store.Id));
        Assert.Equal(RefundProcessResult.Processed, await processor.ResolveUnknownAsync(store.Tenant, store.Id));

        Assert.Equal(RefundState.Failed, store.State);
        Assert.False(Refund.IsReserved(store.State));
        Assert.Equal(1, provider.Submissions);
    }

    [Fact]
    public async Task TimeoutRecordsUnknownAndRecoveryOnlyQueriesTheOriginalKey()
    {
        var (store, provider, processor) = Setup();
        provider.Submit = (_, _, _, _) => throw new TimeoutException("opaque provider message");
        provider.Consult = key =>
        {
            Assert.Equal(store.OperationKey, key);
            return new(ProviderStatus.Declined, null);
        };

        Assert.Equal(RefundProcessResult.StillUnknown, await processor.ProcessAsync(store.Tenant, store.Id));
        Assert.Equal(RefundState.Unknown, store.State);
        Assert.Equal("ProviderCallFailed", store.Reason);
        Assert.Equal(RefundProcessResult.AlreadyProcessed, await processor.ProcessAsync(store.Tenant, store.Id));
        Assert.Equal(RefundProcessResult.Processed, await processor.ResolveUnknownAsync(store.Tenant, store.Id));
        Assert.Equal(RefundState.Failed, store.State);
        Assert.Equal(1, provider.Submissions);
        Assert.Equal(1, provider.Consultations);
    }

    [Fact]
    public async Task CallerCancellationDuringSubmissionRecordsUnknownAndPropagates()
    {
        using var caller = new CancellationTokenSource();
        var (store, provider, processor) = Setup();
        provider.Submit = (_, _, _, token) =>
        {
            caller.Cancel();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => processor.ProcessAsync(store.Tenant, store.Id, caller.Token));
        Assert.Equal(RefundState.Unknown, store.State);
        Assert.Equal("ProviderCallCanceled", store.Reason);
    }

    [Fact]
    public async Task StaleTimeoutCannotOverwriteAConfirmedOutcome()
    {
        var (store, provider, processor) = Setup();
        store.OnFirstOutcome = () =>
        {
            store.MoveToConfirmed();
            return false;
        };
        provider.Submit = (_, _, _, _) => throw new TimeoutException();

        Assert.Equal(RefundProcessResult.AlreadyProcessed, await processor.ProcessAsync(store.Tenant, store.Id));
        Assert.Equal(RefundState.Confirmed, store.State);
        Assert.Equal(1, store.OutcomeWrites);
    }

    [Fact]
    public async Task LostStartRaceDoesNotSubmit()
    {
        var (store, provider, processor) = Setup();
        store.IsStartAllowed = false;

        Assert.Equal(RefundProcessResult.LostRace, await processor.ProcessAsync(store.Tenant, store.Id));
        Assert.Equal(0, provider.Submissions);
    }

    [Fact]
    public async Task DispatchCountsEveryRequestedRefund()
    {
        var (store, provider, dispatcher) = SetupDispatch(3);

        var counts = await dispatcher.DispatchAsync(store.Tenant, 3);

        Assert.Equal(3, counts[RefundProcessResult.Processed]);
        Assert.Single(counts);
        Assert.Equal(3, provider.Submissions);
        Assert.All(store.Items, item => Assert.Equal(RefundState.Confirmed, item.State));
    }

    [Fact]
    public async Task DispatchPublishesResultCountersAndATrace()
    {
        var measurements = new List<(string Instrument, long Count, string? Result)>();
        using var meters = new MeterListener();
        meters.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == "Triway.Pay")
                listener.EnableMeasurementEvents(instrument);
        };
        meters.SetMeasurementEventCallback<long>((instrument, count, tags, _) =>
        {
            string? result = null;
            foreach (var tag in tags)
            {
                Assert.Equal("result", tag.Key);
                result = Assert.IsType<string>(tag.Value);
            }
            measurements.Add((instrument.Name, count, result));
        });
        meters.Start();
        var spans = new List<string>();
        using var activities = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Triway.Pay",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => spans.Add(activity.OperationName)
        };
        ActivitySource.AddActivityListener(activities);
        var (store, _, dispatcher) = SetupDispatch(3);
        store.FailingLoadId = store.Items[0].Id;

        await dispatcher.DispatchAsync(store.Tenant, 3);

        Assert.Contains(("triway.refund.dispatch.results", 1L, "ItemFailed"), measurements);
        Assert.Equal(2, measurements.Where(item =>
            item.Instrument == "triway.refund.dispatch.results" && item.Result == "Processed").Sum(item => item.Count));
        Assert.Contains(("triway.refund.item_failed", 1L, null), measurements);
        Assert.Equal("refund.dispatch", Assert.Single(spans));
    }

    [Fact]
    public async Task ConfirmationWriteFailureLogsOnlyIdsAndExceptionTypeAndRethrows()
    {
        var log = new RecordingLog();
        var (store, provider, processor) = Setup(log);
        provider.Submit = (_, _, _, _) => new(ProviderStatus.Captured, new("refund"));
        var failure = new InvalidOperationException("journal write failed");
        store.OnFirstOutcome = () => throw failure;

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(
            () => processor.ProcessAsync(store.Tenant, store.Id)));

        Assert.Equal(1, store.OutcomeWrites);
        Assert.Equal(RefundState.Processing, store.State);
        var entry = Assert.Single(log.Entries);
        Assert.Equal("refund.confirmation_write_failed", entry.Name);
        Assert.Equal(store.Tenant.Value.ToString(), entry.Fields["tenantId"]);
        Assert.Equal(store.Id.ToString(), entry.Fields["refundId"]);
        Assert.Equal(failure.GetType().FullName, entry.Fields["exceptionType"]);
        Assert.Equal(3, entry.Fields.Count);
    }

    [Fact]
    public async Task DispatchLogsOneItemFailureWithIdentityAndExceptionType()
    {
        var log = new RecordingLog();
        var (store, _, dispatcher) = SetupDispatch(2, log);
        store.FailingLoadId = store.Items[0].Id;

        var counts = await dispatcher.DispatchAsync(store.Tenant, 2);

        Assert.Equal(1, counts[RefundProcessResult.ItemFailed]);
        var entry = Assert.Single(log.Entries);
        Assert.Equal("refund.item_failed", entry.Name);
        Assert.Equal(store.Tenant.Value.ToString(), entry.Fields["tenantId"]);
        Assert.Equal(store.Items[0].Id.ToString(), entry.Fields["refundId"]);
        Assert.Equal(typeof(InvalidOperationException).FullName, entry.Fields["exceptionType"]);
        Assert.Equal(3, entry.Fields.Count);
    }

    [Fact]
    public async Task ThrowingLogDoesNotChangeDispatchResults()
    {
        var log = new RecordingLog { IsThrowing = true };
        var (store, _, dispatcher) = SetupDispatch(2, log);
        store.FailingLoadId = store.Items[0].Id;

        var counts = await dispatcher.DispatchAsync(store.Tenant, 2);

        Assert.Equal(1, counts[RefundProcessResult.ItemFailed]);
        Assert.Equal(1, counts[RefundProcessResult.Processed]);
        Assert.Equal(RefundState.Requested, store.Items[0].State);
        Assert.Equal(RefundState.Confirmed, store.Items[1].State);
        Assert.Single(log.Entries);
    }

    [Fact]
    public async Task DispatchCountsItemFailuresAndContinuesAfterProviderAndStoreExceptions()
    {
        var (store, provider, dispatcher) = SetupDispatch(3);
        store.FailingLoadId = store.Items[0].Id;
        provider.Submit = (key, _, _, _) => key == store.Items[1].OperationKey
            ? throw new TimeoutException("opaque provider message")
            : new(ProviderStatus.Captured, new("refund"));

        var counts = await dispatcher.DispatchAsync(store.Tenant, 3);

        Assert.Equal(1, counts[RefundProcessResult.ItemFailed]);
        Assert.Equal(1, counts[RefundProcessResult.StillUnknown]);
        Assert.Equal(1, counts[RefundProcessResult.Processed]);
        Assert.Equal(2, provider.Submissions);
        Assert.Equal(RefundState.Requested, store.Items[0].State);
        Assert.Equal("ProviderCallFailed", store.Items[1].Reason);
        Assert.Equal(RefundState.Confirmed, store.Items[2].State);
    }

    [Fact]
    public async Task DispatchIsolatesFailuresDuringRecoveryAndHonorsItsBatchLimit()
    {
        var (store, provider, dispatcher) = SetupDispatch(3);
        foreach (var item in store.Items)
            item.MoveToUnknown();
        store.FailingLoadId = store.Items[0].Id;
        provider.Consult = _ => new(ProviderStatus.Captured, new("refund"));

        var counts = await dispatcher.DispatchAsync(store.Tenant, 2);

        Assert.Equal(1, counts[RefundProcessResult.ItemFailed]);
        Assert.Equal(1, counts[RefundProcessResult.Processed]);
        Assert.Equal(1, provider.Consultations);
        Assert.Equal(0, provider.Submissions);
        Assert.Equal(RefundState.Unknown, store.Items[2].State);
    }

    [Fact]
    public async Task RefundWithoutEligibleAccountDoesNotStarveNewerRequestsInTheBatch()
    {
        var (store, provider, dispatcher) = SetupDispatch(2);
        store.Items[0].AccountId = Guid.NewGuid();

        var first = await dispatcher.DispatchAsync(store.Tenant, 1);
        var second = await dispatcher.DispatchAsync(store.Tenant, 1);

        Assert.Equal(1, first[RefundProcessResult.NoEligibleAccount]);
        Assert.Equal(1, second[RefundProcessResult.Processed]);
        Assert.Equal(RefundState.Requested, store.Items[0].State);
        Assert.Equal(RefundState.Confirmed, store.Items[1].State);
        Assert.Equal(1, provider.Submissions);
    }

    [Fact]
    public async Task RefundThatStaysUnknownDoesNotStarveRecoveryOfTheOthers()
    {
        var (store, provider, dispatcher) = SetupDispatch(2);
        foreach (var item in store.Items)
            item.MoveToUnknown();
        provider.Consult = key => key == store.Items[0].OperationKey
            ? new(ProviderStatus.Unknown, null)
            : new(ProviderStatus.Captured, new("refund"));

        await dispatcher.DispatchAsync(store.Tenant, 1);
        await dispatcher.DispatchAsync(store.Tenant, 1);

        Assert.Equal(RefundState.Unknown, store.Items[0].State);
        Assert.Equal(RefundState.Confirmed, store.Items[1].State);
        Assert.Equal(0, provider.Submissions);
    }

    [Fact]
    public async Task DispatchCancellationStopsTheBatchAfterRecordingTheReturnedOutcome()
    {
        using var caller = new CancellationTokenSource();
        var (store, provider, dispatcher) = SetupDispatch(2);
        provider.Submit = (_, _, _, token) =>
        {
            Assert.Equal(caller.Token, token);
            caller.Cancel();
            return new(ProviderStatus.Captured, new("refund"));
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => dispatcher.DispatchAsync(store.Tenant, 2, caller.Token));

        Assert.Equal(RefundState.Confirmed, store.Items[0].State);
        Assert.Equal(RefundState.Requested, store.Items[1].State);
        Assert.Equal(1, provider.Submissions);
        Assert.Equal(0, store.RecoveryScans);
    }

    [Fact]
    public async Task DispatchLeavesRequestedRefundsBeyondTheBatchLimit()
    {
        var (store, provider, dispatcher) = SetupDispatch(3);

        var counts = await dispatcher.DispatchAsync(store.Tenant, 2);

        Assert.Equal(2, counts[RefundProcessResult.Processed]);
        Assert.Equal(2, provider.Submissions);
        Assert.Equal(RefundState.Requested, store.Items[2].State);
    }

    [Fact]
    public async Task DispatchWithNothingToDoReturnsEmptyCounts()
    {
        var (store, provider, dispatcher) = SetupDispatch(0);

        Assert.Empty(await dispatcher.DispatchAsync(store.Tenant, 1));
        Assert.Equal(0, provider.Submissions);
        Assert.Equal(1, store.RecoveryScans);
    }

    private static (DispatchStore Store, StubProvider Provider, RefundDispatcher Dispatcher) SetupDispatch(
        int count, IOperationalLog? log = null)
    {
        var store = new DispatchStore(count);
        var provider = new StubProvider { Submit = (_, _, _, _) => new(ProviderStatus.Captured, new("refund")) };
        var account = new ProviderAccount(store.Tenant, store.AccountId, "fake", "test-reference",
            [ProviderCapability.Refund]);
        var processor = new RefundProcessor(store, new ProviderRegistry([(account, provider)]),
            TimeProvider.System, TimeSpan.FromMinutes(5), 50, log);
        return (store, provider, new(store, processor));
    }

    private static (MemoryStore Store, StubProvider Provider, RefundProcessor Processor) Setup(IOperationalLog? log = null)
    {
        var store = new MemoryStore();
        var provider = new StubProvider();
        var account = new ProviderAccount(store.Tenant, store.AccountId, "fake", "test-reference",
            [ProviderCapability.Refund]);
        var unrelated = new ProviderAccount(store.Tenant, Guid.NewGuid(), "fake", "test-reference",
            [ProviderCapability.Refund]);
        return (store, provider, new(store, new ProviderRegistry([(account, provider), (unrelated, new StubProvider())]),
            TimeProvider.System, TimeSpan.FromMinutes(5), 50, log));
    }

    private sealed class DispatchStore : IRefundStore
    {
        public DispatchStore(int count) =>
            Items = Enumerable.Range(0, count).Select(_ => new MemoryStore(Tenant, AccountId)).ToArray();

        public TenantId Tenant { get; } = new(Guid.NewGuid());
        public Guid AccountId { get; } = Guid.NewGuid();
        public MemoryStore[] Items { get; }
        public Guid? FailingLoadId { get; set; }
        public int RecoveryScans { get; private set; }
        private readonly Dictionary<Guid, long> stamps = new();
        private long clock;
        private long Stamp(MemoryStore item) => stamps.GetValueOrDefault(item.Id);

        public Task DeferAsync(TenantId tenant, Guid refundId, CancellationToken ct)
        {
            stamps[refundId] = ++clock;
            return Task.CompletedTask;
        }

        public Task<RefundRequestResult> RequestAsync(TenantId tenant, Guid paymentId, Money amount,
            string key, CancellationToken ct) => throw new NotSupportedException();

        public Task<RefundSnapshot?> LoadAsync(TenantId tenant, Guid refundId, CancellationToken ct) =>
            refundId == FailingLoadId ? throw new InvalidOperationException("injected load failure")
                : Find(refundId).LoadAsync(tenant, refundId, ct);

        public Task<bool> TryStartAsync(TenantId tenant, Guid refundId, RefundTransition transition,
            CancellationToken ct) => Find(refundId).TryStartAsync(tenant, refundId, transition, ct);

        public Task<bool> TryRecordOutcomeAsync(TenantId tenant, Guid refundId, Guid paymentId,
            RefundTransition transition, ProviderReference? reference, CancellationToken ct) =>
            Find(refundId).TryRecordOutcomeAsync(tenant, refundId, paymentId, transition, reference, ct);

        public Task<IReadOnlyList<Guid>> ListRequestedRefundIdsAsync(TenantId tenant, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Guid>>(Items.Where(item => item.State == RefundState.Requested)
                .OrderBy(Stamp).Take(limit).Select(item => item.Id).ToArray());

        public Task<IReadOnlyList<Guid>> ListStuckRefundIdsAsync(TenantId tenant, DateTimeOffset cutoff, int limit,
            CancellationToken ct)
        {
            RecoveryScans++;
            return Task.FromResult<IReadOnlyList<Guid>>(Items.Where(item => item.State == RefundState.Unknown && item.OutcomeWrites == 0) // 0 = já envelheceu
                    .OrderBy(Stamp).Take(limit).Select(item => item.Id).ToArray());
        }

        private MemoryStore Find(Guid refundId) => Items.Single(item => item.Id == refundId);
    }

    private sealed class MemoryStore(TenantId? tenantId = null, Guid? accountId = null) : IRefundStore
    {
        private long version;
        public TenantId Tenant { get; } = tenantId ?? new(Guid.NewGuid());
        public Guid Id { get; } = Guid.NewGuid();
        public Guid PaymentId { get; } = Guid.NewGuid();
        public Guid AccountId { get; set; } = accountId ?? Guid.NewGuid();
        public Money Amount { get; } = Money.Create(500, "BRL");
        public RefundState State { get; private set; } = RefundState.Requested;
        public OperationKey OperationKey => new($"refund-{Id:N}");
        public ProviderReference? Reference { get; private set; }
        public string? Reason { get; private set; }
        public Func<bool>? OnFirstOutcome { get; set; }
        public int OutcomeWrites { get; private set; }
        public bool IsStartAllowed { get; set; } = true;

        public Task<RefundRequestResult> RequestAsync(TenantId tenant, Guid paymentId, Money amount,
            string key, CancellationToken ct) => throw new NotSupportedException();

        public Task<RefundSnapshot?> LoadAsync(TenantId tenant, Guid refundId, CancellationToken ct)
        {
            if (OutcomeWrites > 0)
                Assert.Equal(CancellationToken.None, ct);
            var refund = Refund.Rehydrate(Id, Tenant, PaymentId, Amount, State, version, TimeProvider.System);
            return Task.FromResult<RefundSnapshot?>(new(refund, AccountId, new("capture"), OperationKey));
        }

        public Task<bool> TryStartAsync(TenantId tenant, Guid refundId, RefundTransition transition,
            CancellationToken ct)
        {
            if (IsStartAllowed)
                Apply(transition);
            return Task.FromResult(IsStartAllowed);
        }

        public Task<bool> TryRecordOutcomeAsync(TenantId tenant, Guid refundId, Guid paymentId,
            RefundTransition transition, ProviderReference? reference, CancellationToken ct)
        {
            Assert.Equal(CancellationToken.None, ct);
            if (++OutcomeWrites == 1 && OnFirstOutcome is not null && !OnFirstOutcome())
                return Task.FromResult(false);
            Apply(transition);
            Reference = reference;
            return Task.FromResult(true);
        }

        public Task DeferAsync(TenantId tenant, Guid refundId, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<Guid>> ListRequestedRefundIdsAsync(TenantId tenant, int limit, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListStuckRefundIdsAsync(TenantId tenant, DateTimeOffset cutoff, int limit,
            CancellationToken ct) => throw new NotSupportedException();

        public void MoveToUnknown() { State = RefundState.Unknown; version++; }
        public void MoveToConfirmed() { State = RefundState.Confirmed; version++; }

        private void Apply(RefundTransition transition)
        {
            Assert.Equal(State, transition.From);
            Assert.Equal(version + 1, transition.Version);
            State = transition.To;
            Reason = transition.Reason;
            version = transition.Version;
        }
    }

    private sealed class StubProvider : IPaymentProvider
    {
        public int Submissions { get; private set; }
        public int Consultations { get; private set; }
        public Func<OperationKey, ProviderReference, Money, CancellationToken, ProviderResult> Submit { get; set; } =
            (_, _, _, _) => throw new NotSupportedException();
        public Func<OperationKey, ProviderResult> Consult { get; set; } = _ => throw new NotSupportedException();

        public Task<ProviderResult> Refund(OperationKey key, ProviderReference reference, Money amount,
            CancellationToken ct = default)
        {
            Submissions++;
            return Task.FromResult(Submit(key, reference, amount, ct));
        }

        public Task<ProviderResult> Query(OperationKey key, CancellationToken ct = default)
        {
            Consultations++;
            return Task.FromResult(Consult(key));
        }

        public Task<ProviderResult> Create(OperationKey key, Money amount, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<ProviderResult> Query(ProviderReference reference, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
