namespace Triway.Pay.Modules.Audit.Application;

public abstract record AuditProofResult
{
    private AuditProofResult()
    {
    }

    public sealed record Found(byte[] EventBytes, int LeafIndex, Proof Inclusion, Checkpoint Checkpoint) : AuditProofResult;

    /// <summary>Unknown event or an event of another tenant: deliberately the same answer.</summary>
    public sealed record NotFound : AuditProofResult;

    /// <summary>The log is larger than this instance can reconstruct; proofs are unavailable until subtrees are stored.</summary>
    public sealed record Unavailable : AuditProofResult;

    /// <summary>The event is committed but no signed checkpoint covers it yet.</summary>
    public sealed record PendingCheckpoint(int EventsBehind, DateTimeOffset? LastCheckpointAt) : AuditProofResult;
}

/// <summary>
/// Builds an inclusion proof of one event of the authenticated tenant against the latest signed checkpoint.
/// The tree is rebuilt in memory up to <paramref name="maxLeaves"/> leaves (shortcut: linear cost, upgrade with
/// stored subtrees, see ADR-016). The tree of the latest checkpoint is cached and rebuilds are serialized, so concurrent
/// callers cannot multiply the cost. Any mismatch with the stored checkpoint is an integrity failure, never a result.
/// </summary>
public sealed class GetAuditProof(IAuditLogStore store, IAuditCommitmentKey key, string logId, int maxLeaves = 100_000)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private (int Size, string Root, MerkleTree Tree)? cached;

    public async Task<AuditProofResult> ExecuteAsync(Guid tenantId, Guid eventId, CancellationToken token = default)
    {
        var stored = await store.FindEventAsync(logId, AuditIngestion.TenantPseudonym(tenantId, key),
            eventId.ToString("N"), token);
        if (stored == null)
            return new AuditProofResult.NotFound();

        var checkpoint = (await store.LatestAsync(logId, token))?.Checkpoint;
        if (checkpoint == null || stored.LeafIndex >= checkpoint.Size)
            return new AuditProofResult.PendingCheckpoint(stored.LeafIndex + 1 - (checkpoint?.Size ?? 0), checkpoint?.Time);
        if (checkpoint.Size > maxLeaves)
            return new AuditProofResult.Unavailable();

        await gate.WaitAsync(token);
        try
        {
            var tree = await TreeAsync(checkpoint, token);
            var inclusion = tree.Inclusion(stored.LeafIndex, checkpoint.Size);
            if (!inclusion.VerifyInclusion(stored.CanonicalBytes, checkpoint.Root))
                throw new InvalidDataException("Stored event does not verify against the signed checkpoint.");
            return new AuditProofResult.Found(stored.CanonicalBytes, stored.LeafIndex, inclusion, checkpoint);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<MerkleTree> TreeAsync(Checkpoint checkpoint, CancellationToken token)
    {
        if (cached is { } hit && hit.Size == checkpoint.Size && hit.Root == checkpoint.Root)
            return hit.Tree;
        var leaves = await store.ReadLeavesAsync(logId, checkpoint.Size, token);
        var tree = new MerkleTree();
        foreach (var leaf in leaves)
            tree.Append(leaf.CanonicalBytes);
        if (leaves.Count != checkpoint.Size || tree.Root(checkpoint.Size) != checkpoint.Root)
            throw new InvalidDataException("Stored leaves do not match the signed checkpoint.");
        cached = (checkpoint.Size, checkpoint.Root, tree);
        return tree;
    }
}
