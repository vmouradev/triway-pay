using System.Data;
using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class OutboxOperationsStore(DbContextOptions<PaymentsDbContext> options) : IOutboxOperationsStore
{
    public async Task<IReadOnlyList<DeadEvent>?> ListAsync(Guid tenantId, DeadEventPosition? after, int take,
        CancellationToken ct)
    {
        await using var db = new PaymentsDbContext(options);
        if (!await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM tenants WHERE id = {tenantId}").AnyAsync(ct))
            return null;

        var boundary = after?.DeadAt ?? DateTimeOffset.MaxValue;
        return await db.Database.SqlQuery<DeadEvent>($"""
            SELECT o.event_id AS "Id", o.type AS "EventType", o.attempts AS "Attempts",
                   o.last_error_type AS "LastErrorType", o.dead_at AS "DeadAt", o.created_at AS "CreatedAt",
                   (SELECT count(*)::integer FROM outbox_replays r
                    WHERE r.tenant_id = o.tenant_id AND r.event_id = o.event_id) AS "ReplayCount"
            FROM outbox o
            WHERE o.tenant_id = {tenantId} AND o.dead_at IS NOT NULL AND o.dead_at <= {boundary}
              AND (o.dead_at < {boundary} OR o.event_id > {after?.Id})
            ORDER BY o.dead_at DESC, o.event_id
            LIMIT {take}
            """).ToListAsync(ct);
    }

    public async Task<ReplayResult> ReplayAsync(Guid tenantId, Guid eventId, Principal actor, string reason,
        int maxReplays, CancellationToken ct)
    {
        await using var db = new PaymentsDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        // The update serializes contenders. Early returns roll back both the reset and its row lock.
        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE outbox
            SET dead_at = NULL, attempts = 0, next_attempt_at = GREATEST(clock_timestamp(), created_at),
                last_error_type = NULL
            WHERE tenant_id = {tenantId} AND event_id = {eventId}
              AND dead_at IS NOT NULL AND dispatched_at IS NULL
            """, ct);
        if (updated == 0)
            return ReplayResult.NotFound;

        var count = await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM outbox_replays WHERE tenant_id = {tenantId} AND event_id = {eventId}
            """).SingleAsync(ct);
        if (count >= maxReplays)
            return ReplayResult.LimitReached;

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO outbox_replays (id, tenant_id, event_id, operator_client_id, operator_tenant_id, reason)
            VALUES ({Guid.NewGuid()}, {tenantId}, {eventId}, {actor.ClientId}, {actor.TenantId.Value}, {reason})
            """, ct);
        await transaction.CommitAsync(ct);
        return ReplayResult.Accepted;
    }
}
