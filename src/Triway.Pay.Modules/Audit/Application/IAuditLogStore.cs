namespace Triway.Pay.Modules.Audit.Application;

public sealed record PendingAuditEvent(string LogId, string Tenant, string EventId, string Type,
    int SchemaVersion, DateTimeOffset OccurredAt, string ContentCommitment)
{
    public AuditEvent At(long seq) => new(LogId, Tenant, seq, EventId, Type, SchemaVersion, OccurredAt, ContentCommitment);
}

public sealed record AuditPosition(long Seq, int LeafIndex);
public sealed record AuditLeaf(int LeafIndex, byte[] CanonicalBytes, byte[] LeafHash);
public sealed record SequenceGap(long First, long Last);
public sealed record StoredCheckpoint(Checkpoint Checkpoint, Proof? Consistency);

public interface IAuditLogStore
{
    Task<AuditPosition> AppendAsync(PendingAuditEvent input, CancellationToken token = default);

    async Task<IReadOnlyList<AuditPosition>> AppendBatchAsync(IReadOnlyList<PendingAuditEvent> inputs,
        CancellationToken token = default)
    {
        var positions = new List<AuditPosition>(inputs.Count);
        foreach (var input in inputs)
            positions.Add(await AppendAsync(input, token));
        return positions;
    }

    Task<IReadOnlyList<long>> FindDuplicatesAsync(string logId, string tenant, CancellationToken token = default);
    Task<IReadOnlyList<SequenceGap>> FindGapsAsync(string logId, string tenant, CancellationToken token = default);
    Task<IReadOnlyList<AuditLeaf>> ReadLeavesAsync(string logId, int limit, CancellationToken token = default);
    Task<AuditLeaf?> FindEventAsync(string logId, string tenant, string eventId, CancellationToken token = default);
    Task<StoredCheckpoint?> LatestAsync(string logId, CancellationToken token = default);
    Task SaveAsync(StoredCheckpoint next, CancellationToken token = default);
}
