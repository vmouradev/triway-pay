using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class SpillingPaymentCreatorTests
{
    private readonly TenantId _tenant = new(Guid.NewGuid());
    private const string Operation = "payments.create";
    private readonly CreatePaymentRequest _request = new(200, "BRL", "pix", "ref");
    private readonly Creator _inner = new();
    private readonly Journal _journal = new();
    private readonly Clock _clock = new();
    private readonly SpillingPaymentCreator _creator;

    public SpillingPaymentCreatorTests() =>
        _creator = new(_inner, _journal, new PostgresTransientFailureDetector(), _clock, TimeSpan.FromSeconds(2));

    private Task<CreatePaymentResult> Create(string key = "key", CancellationToken ct = default) =>
        _creator.CreateAsync(_tenant, Operation, key, _request, ct);

    [Fact]
    public void OnlySuccessfulDatabaseResultsCountAsAccepted()
    {
        using var listener = new MeterListener();
        var samples = new List<(long Count, string Tags)>();
        var thread = Environment.CurrentManagedThreadId;
        listener.InstrumentPublished = (instrument, meter) =>
        {
            if (instrument.Meter.Name == "Triway.Pay" && instrument.Name == "triway.payment.accepted")
                meter.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            if (Environment.CurrentManagedThreadId == thread)
                samples.Add((value, string.Join(",", tags.ToArray().Select(t => $"{t.Key}={t.Value}"))));
        });
        listener.Start();

        PaymentIngestMetrics.DatabaseResult(new(CreatePaymentOutcome.Conflict, null));
        PaymentIngestMetrics.DatabaseResult(new(CreatePaymentOutcome.RejectedByPolicy, null));
        Assert.Empty(samples);
        PaymentIngestMetrics.DatabaseResult(new(CreatePaymentOutcome.Succeeded, Guid.NewGuid()));
        Assert.Equal((1L, "mode=db"), Assert.Single(samples));
    }

    [Fact]
    public void StoreUsesRandomIdsUnlessJournalIsEnabled()
    {
        var options = new DbContextOptionsBuilder<PaymentsDbContext>().UseNpgsql("Host=localhost").Options;
        PaymentIdempotencyService Store(bool isEnabled) =>
            new(options, new(Money.Create(1000, "BRL")), _clock, TimeSpan.FromDays(1), isEnabled);

        var service = Store(false);
        Assert.NotEqual(service.NewPaymentId(_tenant, Operation, "key"), service.NewPaymentId(_tenant, Operation, "key"));
        Assert.Equal(PaymentIdentity.For(_tenant, Operation, "key"), Store(true).NewPaymentId(_tenant, Operation, "key"));
    }

    [Fact]
    public async Task TransientFailureWaitsForAppendThenReturnsTheRecordedIdentity()
    {
        var ack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _journal.Completion = ack.Task;
        var pending = Create();
        Assert.False(pending.IsCompleted);
        var id = PaymentIdentity.For(_tenant, Operation, "key");
        Assert.Equal(new PaymentIngestRecord(id, _tenant, Operation, "key", _request, _clock.GetUtcNow()),
            Assert.Single(_journal.Records));
        ack.SetResult();
        Assert.Equal(new CreatePaymentResult(CreatePaymentOutcome.Succeeded, id), await pending);
    }

    [Fact]
    public async Task PrimaryModeNeverTouchesTheDatabasePathAndStillWaitsForAppend()
    {
        var primary = new SpillingPaymentCreator(_inner, _journal, new PostgresTransientFailureDetector(), _clock,
            TimeSpan.FromSeconds(2), isPrimary: true);
        var ack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _journal.Completion = ack.Task;

        var pending = primary.CreateAsync(_tenant, Operation, "key", _request);
        Assert.False(pending.IsCompleted);
        ack.SetResult();

        var id = PaymentIdentity.For(_tenant, Operation, "key");
        Assert.Equal(new CreatePaymentResult(CreatePaymentOutcome.Succeeded, id), await pending);
        Assert.Equal(0, _inner.Calls);
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            primary.CreateAsync(_tenant, Operation, " ", _request));
        Assert.Single(_journal.Records);
    }

    [Fact]
    public async Task AmountAboveThePolicyIsRejectedBeforeTheJournalButAWithinLimitOneIsQueued()
    {
        var policy = new Triway.Pay.Modules.Payments.Domain.PaymentPolicy(Triway.Pay.SharedKernel.Money.Create(1_000, "BRL"));
        var primary = new SpillingPaymentCreator(_inner, _journal, new PostgresTransientFailureDetector(), _clock,
            TimeSpan.FromSeconds(2), isPrimary: true, policy);

        var above = await primary.CreateAsync(_tenant, Operation, "above", _request with { AmountMinor = 1_001 });
        Assert.Equal(new CreatePaymentResult(CreatePaymentOutcome.RejectedByPolicy, null), above);
        Assert.Empty(_journal.Records);

        var within = await primary.CreateAsync(_tenant, Operation, "within", _request with { AmountMinor = 1_000 });
        Assert.Equal(CreatePaymentOutcome.Succeeded, within.Outcome);
        Assert.Single(_journal.Records);
    }

    [Fact]
    public async Task BreakerAllowsOnlyOneProbeAndClosesOnSuccess()
    {
        var first = await Create();
        _clock.Advance(1);
        Assert.Equal(first, await Create());
        Assert.Equal(1, _inner.Calls);
        _clock.Advance(1);
        var probe = new TaskCompletionSource<CreatePaymentResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _inner.Response = () => probe.Task;
        var probing = Create();
        Assert.False(probing.IsCompleted);
        Assert.Equal(first, await Create().WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(2, _inner.Calls);
        probe.SetResult(first);
        Assert.Equal(first, await probing);
        Assert.Equal(first, await Create());
        Assert.Equal(3, _inner.Calls);
        Assert.Equal(3, _journal.Records.Count);
    }

    [Fact]
    public async Task FailedProbeOpensForAnotherIntervalAndInvalidRequestsNeverSpill()
    {
        await Create();
        _clock.Advance(2);
        await Create();
        await Create();
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Create(" "));
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            _creator.CreateAsync(_tenant, Operation, "key", _request with { AmountMinor = 0 }));
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            _creator.CreateAsync(_tenant, Operation, "key", _request with { Currency = "USD" }));
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            _creator.CreateAsync(_tenant, Operation, "key", _request with { Method = "invalid" }));
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            _creator.CreateAsync(_tenant, Operation, "key", _request with { MerchantReference = "a\0b" }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create(ct: new(true)));
        Assert.Equal(2, _inner.Calls);
        Assert.Equal(3, _journal.Records.Count);
    }

    [Theory]
    [InlineData(CreatePaymentOutcome.Conflict)]
    [InlineData(CreatePaymentOutcome.RejectedByPolicy)]
    public async Task DefinitiveResultsAndBugsNeverSpill(CreatePaymentOutcome outcome)
    {
        _inner.Response = () => throw new InvalidOperationException();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create());
        _inner.Response = () => Task.FromResult(new CreatePaymentResult(outcome, null));
        Assert.Equal(outcome, (await Create()).Outcome);
        Assert.Empty(_journal.Records);
    }

    [Fact]
    public async Task JournalFailureIsTransientAndCallerCancellationIsPreserved()
    {
        _journal.Completion = Task.FromException(new InvalidOperationException("full"));
        var error = await Assert.ThrowsAsync<PaymentJournalUnavailableException>(() => Create());
        Assert.True(new PostgresTransientFailureDetector().IsTransient(error));
        using var cancel = new CancellationTokenSource();
        _journal.Completion = Task.Delay(Timeout.Infinite, cancel.Token);
        var pending = Create(ct: cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    private sealed class Clock : TimeProvider
    {
        private long _seconds;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddSeconds(_seconds);
        public override long GetTimestamp() => _seconds;
        public override long TimestampFrequency => 1;
        public void Advance(int seconds) => _seconds += seconds;
    }

    private sealed class Creator : IPaymentCreator
    {
        public int Calls { get; private set; }
        public Func<Task<CreatePaymentResult>> Response { get; set; } = () => throw new TimeoutException();

        public Task<CreatePaymentResult> CreateAsync(TenantId tenantId, string operation, string idempotencyKey,
            CreatePaymentRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return Response();
        }
    }

    private sealed class Journal : IPaymentIngestJournal
    {
        public List<PaymentIngestRecord> Records { get; } = [];
        public Task Completion { get; set; } = Task.CompletedTask;
        public Task AppendAsync(PaymentIngestRecord record, CancellationToken cancellationToken)
        {
            Records.Add(record);
            return Completion;
        }

        public Task<IReadOnlyList<IPaymentIngestEntry>> FetchAsync(int maxCount, TimeSpan maxWait,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
