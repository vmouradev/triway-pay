using System.Data;
using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class OutboxRelay(
    DbContextOptions<PaymentsDbContext> options, IEventPublisher publisher, TimeProvider clock,
    OutboxRetryPolicy? retryPolicy = null, IntegrationEventCatalog? catalog = null)
{
    private readonly OutboxRetryPolicy retry = retryPolicy ?? new();

    public const int MaxBatchSize = 100;

    /// <summary>Publishes up to <paramref name="maxEvents"/> due events in one transaction, falling back to one by one on failure.</summary>
    public async Task<int> DispatchBatchAsync(TenantId tenantId, int maxEvents, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEvents, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxEvents, MaxBatchSize);
        if (await TryPublishBatchAsync(tenantId, maxEvents, cancellationToken) is { } published)
            return published;

        var dispatched = 0;
        while (dispatched < maxEvents && await DispatchNextAsync(tenantId, cancellationToken))
            dispatched++;
        return dispatched;
    }

    private async Task<int?> TryPublishBatchAsync(TenantId tenantId, int maxEvents, CancellationToken cancellationToken)
    {
        await using var db = new PaymentsDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var pending = await ClaimDueAsync(db, tenantId, maxEvents, cancellationToken);
        if (pending.Count == 0)
            return 0;

        try
        {
            await publisher.PublishBatchAsync([.. pending.Select(ToMessage)], cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return null;
        }

        var dispatchedAt = clock.GetUtcNow().ToUniversalTime();
        var eventIds = pending.Select(row => row.EventId).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE outbox SET dispatched_at = {dispatchedAt}
            WHERE tenant_id = {tenantId.Value} AND event_id = ANY({eventIds})
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return pending.Count;
    }

    /// <summary>Publishes the first unlocked due event for the authorized tenant.</summary>
    public async Task<bool> DispatchNextAsync(TenantId tenantId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        await using var db = new PaymentsDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var pending = await ClaimDueAsync(db, tenantId, 1, cancellationToken);
        if (pending.SingleOrDefault() is not { } row)
            return false;

        try
        {
            await publisher.PublishAsync(ToMessage(row), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure)
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
                await RecordFailureAsync(db, row, failure.GetType().Name);
            }
            catch (Exception)
            {
                // Falha ao registrar (ex.: banco indisponível) não pode mascarar a exceção original do publisher.
                // O evento segue vencido e será tentado de novo no próximo ciclo.
            }

            throw;
        }

        // A failure after confirmation and before commit leaves the event pending for redelivery.
        var dispatchedAt = clock.GetUtcNow().ToUniversalTime();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE outbox SET dispatched_at = {dispatchedAt}
            WHERE tenant_id = {tenantId.Value} AND event_id = {row.EventId}
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private Task<List<PendingEvent>> ClaimDueAsync(PaymentsDbContext db, TenantId tenantId, int limit,
        CancellationToken cancellationToken) => db.Database.SqlQuery<PendingEvent>($"""
            SELECT event_id AS "EventId", type AS "Type", version AS "SchemaVersion",
                   tenant_id AS "TenantId", aggregate_id AS "AggregateId", aggregate_version AS "AggregateVersion",
                   created_at AS "OccurredAtUtc", correlation_id AS "CorrelationId", causation_id AS "CausationId",
                   payload::text AS "Payload", attempts AS "Attempts"
            FROM outbox
            WHERE tenant_id = {tenantId.Value} AND dispatched_at IS NULL AND dead_at IS NULL
                AND next_attempt_at <= {clock.GetUtcNow().ToUniversalTime()}
            ORDER BY next_attempt_at, created_at, event_id
            LIMIT {limit}
            FOR UPDATE SKIP LOCKED
            """).ToListAsync(cancellationToken);

    private IntegrationEvent ToMessage(PendingEvent row) => new(row.EventId, row.Type, row.SchemaVersion,
        row.TenantId, row.AggregateId, row.AggregateVersion, row.OccurredAtUtc, row.CorrelationId, row.CausationId,
        row.Payload, catalog);

    private async Task RecordFailureAsync(PaymentsDbContext db, PendingEvent row, string errorType)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        var delay = retry.NextDelay(checked(row.Attempts + 1));
        DateTimeOffset? deadAt = delay is null ? now : null;
        var nextAttempt = now + delay;

        // Rollback released the lock. A competing relay may already have advanced this event.
        await using var transaction = await db.Database.BeginTransactionAsync(CancellationToken.None);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE outbox
            SET attempts = attempts + 1, last_error_type = left({errorType}, 128),
                next_attempt_at = COALESCE({nextAttempt}, next_attempt_at), dead_at = {deadAt}
            WHERE tenant_id = {row.TenantId} AND event_id = {row.EventId}
                AND dispatched_at IS NULL AND dead_at IS NULL AND attempts = {row.Attempts}
            """, CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);
    }

    public async Task<long> CountDeadAsync(TenantId tenantId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        await using var db = new PaymentsDbContext(options);
        return await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM outbox WHERE tenant_id = {tenantId.Value} AND dead_at IS NOT NULL
            """).SingleAsync(cancellationToken);
    }

    /// <summary>Includes delayed retries and excludes quarantined events.</summary>
    public async Task<TimeSpan?> GetOldestPendingAgeAsync(TenantId tenantId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        await using var db = new PaymentsDbContext(options);
        var oldest = await db.Database.SqlQuery<DateTimeOffset?>($"""
            SELECT min(created_at) AS "Value" FROM outbox
            WHERE tenant_id = {tenantId.Value} AND dispatched_at IS NULL AND dead_at IS NULL
            """).SingleAsync(cancellationToken);
        if (oldest is null)
            return null;

        var age = clock.GetUtcNow() - oldest.Value;
        return age < TimeSpan.Zero ? TimeSpan.Zero : age;
    }

    private sealed record PendingEvent(Guid EventId, string Type, int SchemaVersion, Guid TenantId,
        Guid AggregateId, long AggregateVersion, DateTimeOffset OccurredAtUtc, string? CorrelationId,
        string? CausationId, string Payload, int Attempts);
}
