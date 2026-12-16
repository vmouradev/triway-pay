using System.Diagnostics;
using Triway.Pay.Modules.Audit;
using Triway.Pay.Modules.Audit.Application;
using Triway.Pay.SharedKernel.Messaging;
using Xunit.Abstractions;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

/// <summary>
/// Development measurement (not a benchmark): prints timings, asserts only correctness (never time).
/// Single tenant, single log, PostgreSQL in a test container, no network.
/// </summary>
public sealed class AuditMeasurementTests(PostgresFixture fixture, ITestOutputHelper output) : IClassFixture<PostgresFixture>
{
    private readonly IAuditLogStore store = new PostgresAuditLogStore(fixture.Options);
    private readonly DevelopmentCommitmentKey key = new();
    private readonly Guid tenant = Guid.NewGuid();

    private (IntegrationEvent Message, PendingAuditEvent Pending) Event(string log)
    {
        var message = new IntegrationEvent(Guid.NewGuid(), "PaymentCaptured", 1, tenant,
            Guid.NewGuid(), 2, DateTimeOffset.UtcNow, "private", null, "{}");
        return (message, AuditIngestion.Map(message, log, key));
    }

    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    private static double Percentile(List<long> sorted, double p) =>
        Ms(sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)]);

    private async Task<(List<IntegrationEvent> Messages, List<long> Latencies, long Total)> AppendAsync(
        string log, int count, int concurrency)
    {
        var events = Enumerable.Range(0, count).Select(_ => Event(log)).ToList();
        var latencies = new List<long>(count);
        using var gate = new SemaphoreSlim(concurrency);
        var total = Stopwatch.StartNew();
        await Task.WhenAll(events.Select(async e =>
        {
            await gate.WaitAsync();
            try
            {
                var t = Stopwatch.GetTimestamp();
                await store.AppendAsync(e.Pending);
                var elapsed = Stopwatch.GetTimestamp() - t;
                lock (latencies)
                    latencies.Add(elapsed);
            }
            finally
            {
                gate.Release();
            }
        }));
        total.Stop();
        Assert.Equal(count, latencies.Count);
        Assert.Empty(await store.FindGapsAsync(log, events[0].Pending.Tenant));
        Assert.Empty(await store.FindDuplicatesAsync(log, events[0].Pending.Tenant));
        Assert.Equal(count, (await store.ReadLeavesAsync(log, count + 1)).Count);
        return (events.Select(e => e.Message).ToList(), latencies, total.ElapsedTicks);
    }

    [Fact]
    public async Task MeasureAppendThroughputAndLatency()
    {
        const int count = 1000;
        foreach (var concurrency in new[] { 1, 8 })
        {
            var (_, latencies, total) = await AppendAsync(Guid.NewGuid().ToString("N"), count, concurrency);
            latencies.Sort();
            output.WriteLine($"MEASURE append n={count} concurrency={concurrency} total_ms={Ms(total):F1} " +
                $"events_per_s={count / (Ms(total) / 1000):F1} p50_ms={Percentile(latencies, .5):F2} " +
                $"p95_ms={Percentile(latencies, .95):F2} max_ms={Ms(latencies[^1]):F2}");
        }
    }

    [Theory]
    [InlineData(100)]
    [InlineData(1000)]
    [InlineData(5000)]
    public async Task MeasureCheckpointAndProofs(int leaves)
    {
        using var signer = new DevelopmentSigner("measure");
        var keys = new Dictionary<string, byte[]> { [signer.KeyId] = signer.PublicKey };
        var log = Guid.NewGuid().ToString("N");
        var create = new CreateCheckpoint(store, signer, TimeProvider.System);
        var half = leaves / 2;

        var (first, _, _) = await AppendAsync(log, half, 8);
        var trusted = await create.ExecuteAsync(log);
        var (second, _, _) = await AppendAsync2(log, leaves - half);
        var watch = Stopwatch.StartNew();
        var checkpoint = await create.ExecuteAsync(log);
        var checkpointMs = Ms(watch.ElapsedTicks);
        Assert.Equal(leaves, checkpoint.Size);
        var stored = (await store.LatestAsync(log))!;
        Assert.NotNull(stored.Consistency);

        var target = second[^1];
        var proofs = new GetAuditProof(store, key, log);
        watch.Restart();
        var cold = Assert.IsType<AuditProofResult.Found>(await proofs.ExecuteAsync(tenant, target.EventId));
        var coldMs = Ms(watch.ElapsedTicks);
        watch.Restart();
        var warm = Assert.IsType<AuditProofResult.Found>(await proofs.ExecuteAsync(tenant, first[0].EventId));
        var warmMs = Ms(watch.ElapsedTicks);

        watch.Restart();
        var okInclusion = OfflineVerifier.Verify(cold.EventBytes, cold.Inclusion, cold.Checkpoint, keys);
        var okConsistency = OfflineVerifier.Verify(warm.EventBytes, warm.Inclusion, warm.Checkpoint, keys,
            trusted, stored.Consistency);
        var verifyMs = Ms(watch.ElapsedTicks);
        Assert.Equal(VerificationResult.Valid, okInclusion);
        Assert.Equal(VerificationResult.Valid, okConsistency);

        output.WriteLine($"MEASURE proofs leaves={leaves} checkpoint_ms={checkpointMs:F1} " +
            $"inclusion_cold_ms={coldMs:F1} inclusion_warm_ms={warmMs:F1} offline_verify_both_ms={verifyMs:F2}");
    }

    // Appends on top of an existing log: the completeness check in AppendAsync expects the whole log, so count it here.
    private async Task<(List<IntegrationEvent> Messages, int _, int __)> AppendAsync2(string log, int count, int concurrency = 8)
    {
        var events = Enumerable.Range(0, count).Select(_ => Event(log)).ToList();
        using var gate = new SemaphoreSlim(concurrency);
        await Task.WhenAll(events.Select(async e =>
        {
            await gate.WaitAsync();
            try { await store.AppendAsync(e.Pending); } finally { gate.Release(); }
        }));
        Assert.Empty(await store.FindGapsAsync(log, events[0].Pending.Tenant));
        Assert.Empty(await store.FindDuplicatesAsync(log, events[0].Pending.Tenant));
        return (events.Select(e => e.Message).ToList(), 0, 0);
    }

    [Fact]
    public async Task MeasureCheckpointLagAndPendingProof()
    {
        using var signer = new DevelopmentSigner("lag");
        var log = Guid.NewGuid().ToString("N");
        var create = new CreateCheckpoint(store, signer, TimeProvider.System);
        var proofs = new GetAuditProof(store, key, log);

        async Task<int> LagAsync() =>
            (await store.ReadLeavesAsync(log, int.MaxValue - 1)).Count - (int)((await store.LatestAsync(log))?.Checkpoint.Size ?? 0);

        // Sequential, so list order is leaf order; EventsBehind counts leaves up to and including the requested event.
        var (firstBatch, _, _) = await AppendAsync(log, 100, 1);
        var lagBefore = await LagAsync();
        var pending = Assert.IsType<AuditProofResult.PendingCheckpoint>(await proofs.ExecuteAsync(tenant, firstBatch[^1].EventId));
        Assert.Equal(100, lagBefore);
        Assert.Equal(100, pending.EventsBehind);
        Assert.Null(pending.LastCheckpointAt);

        await create.ExecuteAsync(log);
        var lagAfter = await LagAsync();
        Assert.Equal(0, lagAfter);
        Assert.IsType<AuditProofResult.Found>(await proofs.ExecuteAsync(tenant, firstBatch[99].EventId));

        var (secondBatch, _, _) = await AppendAsync2(log, 50, 1);
        var lagMid = await LagAsync();
        Assert.Equal(50, lagMid);
        Assert.IsType<AuditProofResult.Found>(await proofs.ExecuteAsync(tenant, firstBatch[0].EventId));
        var behind = Assert.IsType<AuditProofResult.PendingCheckpoint>(await proofs.ExecuteAsync(tenant, secondBatch[^1].EventId));
        Assert.Equal(50, behind.EventsBehind);
        Assert.NotNull(behind.LastCheckpointAt);

        await create.ExecuteAsync(log);
        Assert.Equal(0, await LagAsync());
        Assert.IsType<AuditProofResult.Found>(await proofs.ExecuteAsync(tenant, secondBatch[^1].EventId));

        output.WriteLine($"MEASURE lag appended=100 lag_before_checkpoint={lagBefore} proof_before=PendingCheckpoint(behind={pending.EventsBehind}) " +
            $"lag_after_checkpoint={lagAfter} then_appended=50 lag={lagMid} proof_new_event=PendingCheckpoint(behind={behind.EventsBehind}) " +
            "proof_old_event=Found lag_after_second_checkpoint=0 proof_new_event=Found");
    }
}
