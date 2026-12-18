using System.Diagnostics.Metrics;
using Triway.Pay.Api;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Api.Tests;

public sealed class CachedPaymentReaderTests
{
    private readonly TenantId _tenant = new(Guid.NewGuid());
    private readonly Guid _payment = Guid.NewGuid();
    private readonly Clock _clock = new();
    private readonly Inner _inner;
    private readonly CachedPaymentReader _reader;

    public CachedPaymentReaderTests()
    {
        _inner = new Inner();
        _inner.Orders[(_tenant.Value, _payment)] = PaymentOrder.Rehydrate(_payment, _tenant, Money.Create(500, "BRL"),
            PaymentState.Created, 0, _clock);
        _reader = new CachedPaymentReader(_inner, TimeSpan.FromSeconds(5), _clock);
    }

    [Fact]
    public async Task MeterReportsOnlyCacheNamesAndResults()
    {
        using var listener = new MeterListener();
        var samples = new System.Collections.Concurrent.ConcurrentBag<string>();
        listener.InstrumentPublished = (instrument, meter) =>
        {
            if (instrument.Meter.Name == "Triway.Pay" && instrument.Name == "triway.cache.lookup")
                meter.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
            samples.Add($"{value} " + string.Join(" ", tags.ToArray().Select(t => $"{t.Key}={t.Value}"))));
        listener.Start();

        await _reader.FindAsync(_tenant, _payment);
        await _reader.FindAsync(_tenant, _payment);
        var cache = new CredentialOutageCache(TimeSpan.FromSeconds(60), _clock, TimeSpan.FromSeconds(5));
        var client = Guid.NewGuid();
        Assert.Null(cache.TryGetFresh(client));
        cache.Remember(client, new(new(_tenant, client, "test", [], null), new(_tenant, TenantStatus.Active), new byte[32]));
        Assert.NotNull(cache.TryGetFresh(client));
        Assert.NotNull(cache.TryGet(client));
        _clock.Advance(61);
        Assert.Null(cache.TryGet(client));

        Assert.Contains("1 cache=payment_read result=miss", samples);
        Assert.Contains("1 cache=payment_read result=hit", samples);
        Assert.Contains("1 cache=credential result=miss", samples);
        Assert.Contains("1 cache=credential result=hit", samples);
    }

    [Fact]
    public async Task HitWithinTtlSkipsTheStoreAndReturnsAnEquivalentFreshAggregate()
    {
        var first = await _reader.FindAsync(_tenant, _payment);
        var second = await _reader.FindAsync(_tenant, _payment);

        Assert.Equal(1, _inner.Calls);
        Assert.NotSame(first, second);
        Assert.Equal((first!.Id, first.State, first.Amount), (second!.Id, second.State, second.Amount));
    }

    [Fact]
    public async Task EntryExpiresAndReflectsTheNewState()
    {
        await _reader.FindAsync(_tenant, _payment);
        _inner.Orders[(_tenant.Value, _payment)] = PaymentOrder.Rehydrate(_payment, _tenant, Money.Create(500, "BRL"),
            PaymentState.Captured, 3, _clock);
        _clock.Advance(5);

        Assert.Equal(PaymentState.Captured, (await _reader.FindAsync(_tenant, _payment))!.State);
        Assert.Equal(2, _inner.Calls);
    }

    [Fact]
    public async Task MissingPaymentIsNeverCachedAndAnotherTenantNeverSeesTheEntry()
    {
        var other = new TenantId(Guid.NewGuid());
        Assert.Null(await _reader.FindAsync(other, _payment));
        Assert.Null(await _reader.FindAsync(other, _payment));
        Assert.Equal(2, _inner.Calls);

        await _reader.FindAsync(_tenant, _payment);
        Assert.Null(await _reader.FindAsync(other, _payment));
        Assert.Equal(4, _inner.Calls);
    }

    [Fact]
    public async Task ConcurrentMissesShareASingleLoad()
    {
        _inner.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = Enumerable.Range(0, 20).Select(_ => _reader.FindAsync(_tenant, _payment)).ToArray();
        _inner.Gate.SetResult();

        Assert.All(await Task.WhenAll(calls), order => Assert.Equal(_payment, order!.Id));
        Assert.Equal(1, _inner.Calls);
    }

    [Fact]
    public async Task CancelledCallerDoesNotFailTheSharedLoad()
    {
        _inner.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();
        var cancelled = _reader.FindAsync(_tenant, _payment, cancel.Token);
        var waiting = _reader.FindAsync(_tenant, _payment);
        cancel.Cancel();
        _inner.Gate.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.Equal(_payment, (await waiting)!.Id);
    }

    [Fact]
    public async Task LoadFinishedAfterEveryCallerCancelledDoesNotLeaveStaleStateBehind()
    {
        _inner.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();
        var cancelled = _reader.FindAsync(_tenant, _payment, cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        _inner.Gate.SetResult();
        _inner.Gate = null;
        await Task.Delay(50);

        _inner.Orders[(_tenant.Value, _payment)] = PaymentOrder.Rehydrate(_payment, _tenant, Money.Create(500, "BRL"),
            PaymentState.Captured, 3, _clock);
        _clock.Advance(60);

        Assert.Equal(PaymentState.Captured, (await _reader.FindAsync(_tenant, _payment))!.State);
        Assert.Equal(2, _inner.Calls);
    }

    [Fact]
    public async Task DetailIsCachedWithinTheTtlAndRefreshedAfterwardsAndMissesAreNotCached()
    {
        var detail = new PaymentDetail(_payment, PaymentState.Pending, 500, "BRL", _clock.GetUtcNow(), null, null);
        _inner.Detail = detail;

        Assert.Equal(detail, await _reader.FindDetailAsync(_tenant, _payment, default));
        Assert.Equal(detail, await _reader.FindDetailAsync(_tenant, _payment, default));
        Assert.Equal(1, _inner.DetailCalls);

        _clock.Advance(5);
        Assert.Equal(detail, await _reader.FindDetailAsync(_tenant, _payment, default));
        Assert.Equal(2, _inner.DetailCalls);

        var other = new TenantId(Guid.NewGuid());
        _inner.Detail = null;
        Assert.Null(await _reader.FindDetailAsync(other, _payment, default));
        Assert.Null(await _reader.FindDetailAsync(other, _payment, default));
        Assert.Equal(4, _inner.DetailCalls);
    }

    [Fact]
    public void CredentialCacheNeverExceedsItsCapacityUnderConcurrentInserts()
    {
        var cache = new CredentialOutageCache(TimeSpan.FromSeconds(60), _clock, TimeSpan.FromSeconds(5));
        StoredApiCredential Credential(Guid client) =>
            new(new(_tenant, client, "test", [], null), new(_tenant, TenantStatus.Active), new byte[32]);

        Parallel.For(0, 20_000, new ParallelOptions { MaxDegreeOfParallelism = 32 },
            _ => { var client = Guid.NewGuid(); cache.Remember(client, Credential(client)); });

        Assert.True(cache.Count <= 4096, $"count={cache.Count}");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("31")]
    [InlineData("1.5")]
    public void InvalidTtlRefusesToStart(string value)
    {
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder();
        builder.Configuration[CachedPaymentReader.Key] = value;

        Assert.Throws<RateLimitConfigurationException>(() => CachedPaymentReader.ReadTtl(builder.Configuration));
    }

    [Fact]
    public void AbsentTtlDisablesTheCache() =>
        Assert.Null(CachedPaymentReader.ReadTtl(Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder().Configuration));

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch.AddDays(1);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(int seconds) => _now = _now.AddSeconds(seconds);
    }

    private sealed class Inner : IPaymentReader
    {
        public Dictionary<(Guid, Guid), PaymentOrder> Orders { get; } = new();
        public TaskCompletionSource? Gate { get; set; }
        public int Calls { get; private set; }

        public async Task<PaymentOrder?> FindAsync(TenantId tenantId, Guid paymentId, CancellationToken ct = default)
        {
            Calls++;
            if (Gate is not null)
                await Gate.Task;
            return Orders.GetValueOrDefault((tenantId.Value, paymentId));
        }

        public PaymentDetail? Detail { get; set; }
        public int DetailCalls { get; private set; }

        public Task<PaymentDetail?> FindDetailAsync(TenantId tenantId, Guid paymentId, CancellationToken ct)
        {
            DetailCalls++;
            return Task.FromResult(Detail);
        }
    }
}
