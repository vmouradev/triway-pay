using Triway.Pay.Modules.Audit.Application;

namespace Triway.Pay.Modules.Audit.Tests;

public sealed class GetAuditProofTests : IDisposable
{
    private const string Log = "log";
    private readonly DevelopmentSigner signer = new("k1");
    private readonly DevelopmentCommitmentKey key = new();
    private readonly MemoryStore store = new();
    private readonly Guid tenantA = Guid.NewGuid();
    private readonly Guid tenantB = Guid.NewGuid();

    public void Dispose() => signer.Dispose();

    private (Guid EventId, byte[] Bytes) Add(Guid tenant)
    {
        var id = Guid.NewGuid();
        var pseudonym = AuditIngestion.TenantPseudonym(tenant, key);
        var pending = new PendingAuditEvent(Log, pseudonym, id.ToString("N"), "PaymentCaptured", 1,
            DateTimeOffset.UnixEpoch, new string('a', 64));
        return (id, store.Add(pending));
    }

    private Task Checkpoint() => new CreateCheckpoint(store, signer, TimeProvider.System).ExecuteAsync(Log);
    private GetAuditProof UseCase() => new(store, key, Log);

    [Fact]
    public async Task FoundProofVerifiesOfflineAgainstTheLatestCheckpoint()
    {
        Add(tenantB);
        var (id, bytes) = Add(tenantA);
        Add(tenantA);
        await Checkpoint();

        var found = Assert.IsType<AuditProofResult.Found>(await UseCase().ExecuteAsync(tenantA, id));

        Assert.Equal(bytes, found.EventBytes);
        var keys = new Dictionary<string, byte[]> { [signer.KeyId] = signer.PublicKey };
        Assert.Equal(VerificationResult.Valid, OfflineVerifier.Verify(found.EventBytes, found.Inclusion,
            found.Checkpoint, keys, null, null));
    }

    [Fact]
    public async Task AnotherTenantAndAnUnknownEventAreIndistinguishablyNotFound()
    {
        var (id, _) = Add(tenantA);
        await Checkpoint();

        Assert.IsType<AuditProofResult.NotFound>(await UseCase().ExecuteAsync(tenantB, id));
        Assert.IsType<AuditProofResult.NotFound>(await UseCase().ExecuteAsync(tenantA, Guid.NewGuid()));
    }

    [Fact]
    public async Task EventsAfterTheLatestCheckpointArePendingWithTheLag()
    {
        Add(tenantA);
        await Checkpoint();
        Add(tenantA);
        var (id, _) = Add(tenantA);
        Add(tenantA);

        // Counts the events up to and including this one that no checkpoint covers (the later one is not its lag).
        var pending = Assert.IsType<AuditProofResult.PendingCheckpoint>(await UseCase().ExecuteAsync(tenantA, id));
        Assert.Equal(2, pending.EventsBehind);
        Assert.NotNull(pending.LastCheckpointAt);
    }

    [Fact]
    public async Task WithoutAnyCheckpointTheEventIsPending()
    {
        var (id, _) = Add(tenantA);

        var pending = Assert.IsType<AuditProofResult.PendingCheckpoint>(await UseCase().ExecuteAsync(tenantA, id));
        Assert.Equal(1, pending.EventsBehind);
        Assert.Null(pending.LastCheckpointAt);
    }

    [Fact]
    public async Task TheTreeOfTheLatestCheckpointIsReadOnceAcrossConcurrentCalls()
    {
        var ids = Enumerable.Range(0, 5).Select(_ => Add(tenantA).EventId).ToArray();
        await Checkpoint();
        var useCase = UseCase();
        int readsBefore = store.Reads;

        var results = await Task.WhenAll(ids.Concat(ids).Select(id => useCase.ExecuteAsync(tenantA, id)));

        Assert.All(results, r => Assert.IsType<AuditProofResult.Found>(r));
        Assert.Equal(1, store.Reads - readsBefore);
    }

    [Fact]
    public async Task ATamperedStoredLeafNeverBecomesFound()
    {
        var (id, _) = Add(tenantA);
        await Checkpoint();
        store.Tamper(0);

        await Assert.ThrowsAsync<InvalidDataException>(() => UseCase().ExecuteAsync(tenantA, id));
    }

    [Fact]
    public async Task ALogAboveTheReconstructionLimitIsUnavailableNotAnError()
    {
        var (id, _) = Add(tenantA);
        Add(tenantA);
        await Checkpoint();

        Assert.IsType<AuditProofResult.Unavailable>(await new GetAuditProof(store, key, Log, 1).ExecuteAsync(tenantA, id));
    }

    private sealed class MemoryStore : IAuditLogStore
    {
        private readonly List<(PendingAuditEvent Input, long Seq, byte[] Bytes, byte[] Hash)> rows = [];
        private StoredCheckpoint? latest;
        public int Reads { get; private set; }

        public byte[] Add(PendingAuditEvent input)
        {
            long seq = rows.Count(r => r.Input.Tenant == input.Tenant) + 1;
            var bytes = input.At(seq).Encode();
            rows.Add((input, seq, bytes, AuditEvent.LeafHash(bytes)));
            return bytes;
        }

        private IEnumerable<(PendingAuditEvent Input, long Seq, byte[] Bytes, byte[] Hash)> Counted()
        {
            Reads++;
            return rows;
        }

        public void Tamper(int index)
        {
            var row = rows[index];
            var altered = (byte[])row.Bytes.Clone();
            altered[^3] ^= 1;
            rows[index] = row with { Bytes = altered };
        }

        public Task<AuditPosition> AppendAsync(PendingAuditEvent input, CancellationToken token = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<long>> FindDuplicatesAsync(string logId, string tenant, CancellationToken token = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SequenceGap>> FindGapsAsync(string logId, string tenant, CancellationToken token = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<AuditLeaf>> ReadLeavesAsync(string logId, int limit, CancellationToken token = default) =>
            Task.FromResult<IReadOnlyList<AuditLeaf>>(Counted().Take(limit).Select((r, i) => new AuditLeaf(i, r.Bytes, r.Hash)).ToList());

        public Task<AuditLeaf?> FindEventAsync(string logId, string tenant, string eventId, CancellationToken token = default)
        {
            int index = rows.FindIndex(r => r.Input.Tenant == tenant && r.Input.EventId == eventId);
            return Task.FromResult<AuditLeaf?>(index < 0 ? null : new AuditLeaf(index, rows[index].Bytes, rows[index].Hash));
        }

        public Task<StoredCheckpoint?> LatestAsync(string logId, CancellationToken token = default) => Task.FromResult(latest);

        public Task SaveAsync(StoredCheckpoint next, CancellationToken token = default)
        {
            latest = next;
            return Task.CompletedTask;
        }
    }
}
