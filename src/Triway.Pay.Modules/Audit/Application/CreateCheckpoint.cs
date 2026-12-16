namespace Triway.Pay.Modules.Audit.Application;

public sealed class CreateCheckpoint(IAuditLogStore store, ICheckpointSigner signer, TimeProvider clock,
    int maxLeaves = 100_000)
{
    public async Task<Checkpoint> ExecuteAsync(string logId, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLeaves);
        var previous = (await store.LatestAsync(logId, token))?.Checkpoint;
        var leaves = await store.ReadLeavesAsync(logId, checked(maxLeaves + 1), token);
        if (leaves.Count > maxLeaves)
            throw new InvalidOperationException($"Audit reconstruction limit exceeded ({maxLeaves} leaves).");
        if (leaves.Count <= (previous?.Size ?? 0))
            throw new InvalidOperationException("Checkpoint size must increase.");

        var tree = new MerkleTree();
        foreach (var leaf in leaves)
        {
            token.ThrowIfCancellationRequested();
            var audit = Canonical.Read<AuditEvent>(leaf.CanonicalBytes, e => e.Encode());
            if (audit?.LogId != logId || leaf.LeafIndex != tree.Count ||
                !MerkleHash.Matches(MerkleHash.Leaf(leaf.CanonicalBytes), Convert.ToHexStringLower(leaf.LeafHash)))
                throw new InvalidDataException("Invalid audit leaf.");
            tree.Append(leaf.CanonicalBytes);
        }

        var now = clock.GetUtcNow();
        // PostgreSQL timestamps preserve microseconds. Sign exactly the time that will be read back.
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        if (previous != null && (now < previous.Time || tree.Root(previous.Size) != previous.Root))
            throw new InvalidDataException("Checkpoint time or prefix mismatch.");
        var proof = previous == null ? null : tree.Consistency(previous.Size, tree.Count);
        var checkpoint = Checkpoint.Create(logId, tree.Count, tree.Root(tree.Count), now, signer);
        await store.SaveAsync(new(checkpoint, proof), token);
        return checkpoint;
    }
}
