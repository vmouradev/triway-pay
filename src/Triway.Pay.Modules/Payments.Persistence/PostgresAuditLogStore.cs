using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Audit;
using Triway.Pay.Modules.Audit.Application;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class PostgresAuditLogStore(DbContextOptions<PaymentsDbContext> options) : IAuditLogStore
{
    private static Task LockAsync(PaymentsDbContext db, string logId, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({logId}, 51602))", token);

    public async Task<AuditPosition> AppendAsync(PendingAuditEvent input, CancellationToken token = default)
    {
        await using var db = new PaymentsDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var result = await AppendAsync(db, input, token);
        await transaction.CommitAsync(token);
        return result;
    }

    internal static async Task<AuditPosition> AppendAsync(PaymentsDbContext db, PendingAuditEvent input,
        CancellationToken token)
    {
        var id = Guid.ParseExact(input.EventId, "N");
        await LockAsync(db, input.LogId, token);
        var existing = await db.Database.SqlQuery<Replay>($"""
            SELECT seq AS "Seq", leaf_index AS "LeafIndex", canonical_bytes AS "Bytes"
            FROM audit_log_events WHERE event_id = {id} AND log_id = {input.LogId} AND tenant = {input.Tenant}
            """).SingleOrDefaultAsync(token);
        if (existing != null)
        {
            if (!existing.Bytes.AsSpan().SequenceEqual(input.At(existing.Seq).Encode()))
                throw new InvalidOperationException("Conflicting audit event.");
            return new(existing.Seq, existing.LeafIndex);
        }

        var sequences = await db.Database.SqlQuery<long>($"""
            INSERT INTO audit_tenant_sequence (log_id, tenant, last_seq)
            VALUES ({input.LogId}, {input.Tenant}, 1)
            ON CONFLICT (log_id, tenant) DO UPDATE SET last_seq = audit_tenant_sequence.last_seq + 1
            RETURNING last_seq AS "Value"
            """).ToListAsync(token);
        var seq = sequences.Single();
        var bytes = input.At(seq).Encode();
        var hash = AuditEvent.LeafHash(bytes);
        var indices = await db.Database.SqlQuery<int>($"""
            INSERT INTO audit_log_events (log_id, tenant, seq, event_id, canonical_bytes, leaf_hash, leaf_index)
            SELECT {input.LogId}, {input.Tenant}, {seq}, {id}, {bytes}, {hash}, coalesce(max(leaf_index), -1) + 1
            FROM audit_log_events WHERE log_id = {input.LogId}
            ON CONFLICT (event_id) DO NOTHING RETURNING leaf_index AS "Value"
            """).ToListAsync(token);
        if (indices.Count == 0)
            throw new InvalidOperationException("Conflicting audit event.");
        return new(seq, indices.Single());
    }

    public async Task<IReadOnlyList<long>> FindDuplicatesAsync(string logId, string tenant,
        CancellationToken token = default)
    {
        await using var db = new PaymentsDbContext(options);
        return await db.Database.SqlQuery<long>($"""
            SELECT seq AS "Value" FROM audit_log_events
            WHERE log_id = {logId} AND tenant = {tenant}
            GROUP BY seq HAVING count(*) > 1 ORDER BY seq
            """).ToListAsync(token);
    }

    public async Task<IReadOnlyList<SequenceGap>> FindGapsAsync(string logId, string tenant,
        CancellationToken token = default)
    {
        await using var db = new PaymentsDbContext(options);
        return await db.Database.SqlQuery<SequenceGap>($"""
            WITH positions AS (
                SELECT seq FROM audit_log_events WHERE log_id = {logId} AND tenant = {tenant}
                UNION ALL
                SELECT last_seq + 1 FROM audit_tenant_sequence WHERE log_id = {logId} AND tenant = {tenant}
            ), gaps AS (
                SELECT lag(seq, 1, 0::bigint) OVER (ORDER BY seq) + 1 AS start_seq, seq - 1 AS end_seq
                FROM positions
            )
            SELECT start_seq AS "First", end_seq AS "Last" FROM gaps WHERE start_seq <= end_seq ORDER BY start_seq
            """).ToListAsync(token);
    }

    public async Task<IReadOnlyList<AuditLeaf>> ReadLeavesAsync(string logId, int limit,
        CancellationToken token = default)
    {
        await using var db = new PaymentsDbContext(options);
        return await db.Database.SqlQuery<AuditLeaf>($"""
            SELECT leaf_index AS "LeafIndex", canonical_bytes AS "CanonicalBytes", leaf_hash AS "LeafHash"
            FROM audit_log_events WHERE log_id = {logId} ORDER BY leaf_index LIMIT {limit}
            """).ToListAsync(token);
    }

    public async Task<AuditLeaf?> FindEventAsync(string logId, string tenant, string eventId,
        CancellationToken token = default)
    {
        if (!Guid.TryParseExact(eventId, "N", out var id))
            return null;
        await using var db = new PaymentsDbContext(options);
        return await db.Database.SqlQuery<AuditLeaf>($"""
            SELECT leaf_index AS "LeafIndex", canonical_bytes AS "CanonicalBytes", leaf_hash AS "LeafHash"
            FROM audit_log_events WHERE log_id = {logId} AND tenant = {tenant} AND event_id = {id}
            """).SingleOrDefaultAsync(token);
    }

    public async Task<StoredCheckpoint?> LatestAsync(string logId, CancellationToken token = default)
    {
        await using var db = new PaymentsDbContext(options);
        return await LatestAsync(db, logId, token);
    }

    private static async Task<StoredCheckpoint?> LatestAsync(PaymentsDbContext db, string logId, CancellationToken token)
    {
        var row = await db.Database.SqlQuery<CheckpointRow>($"""
            SELECT size AS "Size", root AS "Root", signed_at AS "Time", format_version AS "Version",
                algorithm AS "Algorithm", key_id AS "KeyId", signature AS "Signature", consistency_proof AS "Proof"
            FROM audit_checkpoints WHERE log_id = {logId} ORDER BY size DESC LIMIT 1
            """).SingleOrDefaultAsync(token);
        if (row == null)
            return null;
        Proof? proof = null;
        if (row.Proof != null && !Proof.TryRead(row.Proof, out proof))
            throw new InvalidDataException("Invalid stored consistency proof.");
        return new(new(logId, row.Size, Convert.ToHexStringLower(row.Root), row.Time, row.Version,
            row.Algorithm, row.KeyId, Convert.ToBase64String(row.Signature)), proof);
    }

    public async Task SaveAsync(StoredCheckpoint next, CancellationToken token = default)
    {
        var cp = next.Checkpoint;
        await using var db = new PaymentsDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await LockAsync(db, cp.LogId, token);
        // The store cannot recompute the root cheaply, but it never accepts a size beyond the committed leaves.
        long leaves = await db.Database.SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM audit_log_events WHERE log_id = {cp.LogId}")
            .SingleAsync(token);
        if (cp.Size > leaves)
            throw new InvalidOperationException("Checkpoint is larger than the stored log.");
        var previous = (await LatestAsync(db, cp.LogId, token))?.Checkpoint;
        var proof = next.Consistency;
        if (previous == null ? proof != null :
            cp.Size <= previous.Size || cp.Time < previous.Time || proof == null ||
            proof.Position != previous.Size || proof.Size != cp.Size || !proof.VerifyConsistency(previous.Root, cp.Root))
            throw new InvalidOperationException("Checkpoint does not extend the latest prefix.");

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO audit_checkpoints (log_id, size, root, signed_at, key_id, algorithm, format_version,
                signature, consistency_proof)
            VALUES ({cp.LogId}, {cp.Size}, {Convert.FromHexString(cp.Root)}, {cp.Time}, {cp.KeyId}, {cp.Algorithm},
                {cp.FormatVersion}, {Convert.FromBase64String(cp.Signature)}, {proof?.Encode()})
            """, token);
        await transaction.CommitAsync(token);
    }

    private sealed record Replay(long Seq, int LeafIndex, byte[] Bytes);
    private sealed record CheckpointRow(int Size, byte[] Root, DateTimeOffset Time, int Version,
        string Algorithm, string KeyId, byte[] Signature, byte[]? Proof);
}
