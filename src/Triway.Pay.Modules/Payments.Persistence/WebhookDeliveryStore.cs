using Microsoft.EntityFrameworkCore;
using Triway.Pay.SharedKernel;
using Triway.Pay.SharedKernel.Messaging;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class WebhookDeliveryStore(DbContextOptions<PaymentsDbContext> options,
    TimeSpan? leaseDuration = null, IOperationalLog? log = null, IntegrationEventCatalog? catalog = null) : IWebhookDeliveryStore
{
    private readonly TimeSpan _leaseDuration = leaseDuration is { } duration &&
        (duration < TimeSpan.FromSeconds(5) || duration > TimeSpan.FromMinutes(30))
        ? throw new ArgumentOutOfRangeException(nameof(leaseDuration))
        : leaseDuration ?? TimeSpan.FromMinutes(2);

    private static void EnsureNew(WebhookDelivery delivery)
    {
        if (delivery.State != WebhookDeliveryState.Pending || delivery.Attempts != 0 ||
            delivery.NextAttemptAtUtc != delivery.CreatedAtUtc)
            throw new ArgumentException("Expected a new delivery.", nameof(delivery));
    }

    public async Task EnqueueIfEnabledAsync(WebhookDelivery delivery, CancellationToken cancellationToken)
    {
        EnsureNew(delivery);
        await using var db = new PaymentsDbContext(options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH active AS (
                SELECT tenant_id, id, url FROM webhook_endpoints
                WHERE tenant_id = {delivery.TenantId} AND id = {delivery.EndpointId} AND enabled
                FOR SHARE
            )
            INSERT INTO webhook_deliveries
                (tenant_id, id, endpoint_id, event_id, destination_url, body, state, attempts, next_attempt_at, created_at, updated_at)
            SELECT tenant_id, {delivery.Id}, id, {delivery.EventId}, url, {delivery.Body.ToArray()},
                   'Pending', 0, {delivery.CreatedAtUtc}, {delivery.CreatedAtUtc}, {delivery.CreatedAtUtc}
            FROM active
            ON CONFLICT (tenant_id, event_id, destination_url, endpoint_id) DO NOTHING
            """, cancellationToken);
    }

    public async Task<Guid> EnqueueAsync(WebhookDelivery delivery, CancellationToken cancellationToken = default)
    {
        EnsureNew(delivery);

        await using var db = new PaymentsDbContext(options);
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO webhook_deliveries
                (tenant_id, id, endpoint_id, event_id, destination_url, body, state, attempts, next_attempt_at, created_at, updated_at)
            VALUES ({delivery.TenantId}, {delivery.Id}, {delivery.EndpointId}, {delivery.EventId}, {delivery.DestinationUrl},
                    {delivery.Body.ToArray()}, 'Pending', 0, {delivery.CreatedAtUtc},
                    {delivery.CreatedAtUtc}, {delivery.CreatedAtUtc})
            ON CONFLICT (tenant_id, event_id, destination_url, endpoint_id) DO NOTHING
            """, cancellationToken);
        if (inserted == 1)
            return delivery.Id;

        return await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM webhook_deliveries
            WHERE tenant_id = {delivery.TenantId} AND event_id = {delivery.EventId}
                AND destination_url = {delivery.DestinationUrl}
                AND endpoint_id IS NOT DISTINCT FROM {delivery.EndpointId}
            """).SingleAsync(cancellationToken);
    }

    public async Task<int> ProcessDueAsync(Guid tenantId, DateTimeOffset cutoffUtc, int limit,
        Func<WebhookDelivery, CancellationToken, Task> process, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var cutoff = cutoffUtc.ToUniversalTime();
        var processed = 0;
        var lost = new List<Guid>();
        while (processed < limit)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var owner = Guid.NewGuid();
            var row = await ReserveAsync(tenantId, cutoff, owner, lost.ToArray(), cancellationToken);
            if (row is null)
                break;

            var item = row.Restore(tenantId);
            var quarantine = false;
            try
            {
                await process(item, cancellationToken);
                if (item.NextAttemptAtUtc == row.NextAttemptAt)
                    throw new InvalidOperationException("Missing delivery outcome.");
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Discard even a partial transition made before the callback failed.
                item = row.Restore(tenantId);
                item.Defer(cutoff, TimeSpan.FromMinutes(1));
                quarantine = true;
            }

            if (!await SaveAsync(item, owner))
            {
                // An expired row can already be due again. Leave it for another batch.
                lost.Add(item.Id);
                log?.TryError("webhook.lease_lost", new InvalidOperationException("Lost delivery reservation."),
                    new Dictionary<string, string>
                    {
                        ["tenantId"] = tenantId.ToString("D"),
                        ["deliveryId"] = item.Id.ToString("D")
                    });
            }
            else if (!quarantine)
                processed++;

            cancellationToken.ThrowIfCancellationRequested();
        }
        return processed;
    }

    // Each statement is one PostgreSQL transaction. Dispose the context before returning to the caller.
    private async Task<PendingRow?> ReserveAsync(Guid tenantId, DateTimeOffset cutoff, Guid owner,
        Guid[] lost, CancellationToken cancellationToken)
    {
        await using var db = new PaymentsDbContext(options);
        var rows = await db.Database.SqlQuery<PendingRow>($"""
            WITH candidate AS (
                SELECT id FROM webhook_deliveries
                WHERE tenant_id = {tenantId} AND state = 'Pending' AND next_attempt_at <= {cutoff}
                  AND (locked_until IS NULL OR locked_until <= clock_timestamp())
                  AND id <> ALL({lost})
                ORDER BY next_attempt_at, id
                LIMIT 1 FOR UPDATE SKIP LOCKED
            )
            UPDATE webhook_deliveries AS d
            SET locked_by = {owner}, locked_until = clock_timestamp() + {_leaseDuration}
            FROM candidate
            WHERE d.tenant_id = {tenantId} AND d.id = candidate.id
            RETURNING d.id AS "Id", d.endpoint_id AS "EndpointId", d.event_id AS "EventId", d.destination_url AS "DestinationUrl",
                      d.body AS "Body", d.attempts AS "Attempts", d.created_at AS "CreatedAt",
                      d.updated_at AS "UpdatedAt", d.next_attempt_at AS "NextAttemptAt"
            """).ToListAsync(cancellationToken);
        return rows.SingleOrDefault();
    }

    private async Task<bool> SaveAsync(WebhookDelivery item, Guid owner)
    {
        await using var db = new PaymentsDbContext(options);
        if (item.EndpointId is not Guid endpointId || !RedeliveryPolicy.IsTerminal(item.State))
            return await SaveReservedAsync(db, item, owner);

        await using var transaction = await db.Database.BeginTransactionAsync();
        if (!await SaveReservedAsync(db, item, owner))
            return false;

        var notice = await RecordHealthAsync(db, item, endpointId);
        if (notice != null)
            await OutboxWriter.InsertAsync(db, notice, CancellationToken.None);
        await transaction.CommitAsync();
        if (notice != null)
            log?.TryError(WebhookEndpointDisabled.LogEvent, null, new Dictionary<string, string>
            {
                ["tenantId"] = item.TenantId.ToString("D"),
                ["endpointId"] = endpointId.ToString("D"),
                ["reason"] = WebhookEndpointDisabled.ConsecutiveFailures
            }, WebhookEndpointDisabled.AllowsLogField);
        return true;
    }

    private async Task<IntegrationEvent?> RecordHealthAsync(PaymentsDbContext db, WebhookDelivery item, Guid endpointId)
    {
        if (item.State == WebhookDeliveryState.Delivered)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                WITH locked AS (
                    SELECT failure_streak_count FROM webhook_endpoints
                    WHERE tenant_id = {item.TenantId} AND id = {endpointId} AND enabled
                    FOR NO KEY UPDATE
                )
                UPDATE webhook_endpoints SET failure_streak_count = 0, failure_streak_started_at = NULL
                WHERE tenant_id = {item.TenantId} AND id = {endpointId}
                  AND (SELECT failure_streak_count FROM locked) > 0
                """);
            return null;
        }

        // Read the database clock after locking, including when a concurrent completion held the row.
        var rows = await db.Database.SqlQuery<HealthRow>($"""
            WITH locked AS (
                SELECT failure_streak_count, failure_streak_started_at
                FROM webhook_endpoints
                WHERE tenant_id = {item.TenantId} AND id = {endpointId} AND enabled
                FOR NO KEY UPDATE
            )
            SELECT failure_streak_count AS "Count", failure_streak_started_at AS "StartedAt",
                   clock_timestamp() AS "CheckedAt" FROM locked
            """).ToListAsync();
        if (rows.SingleOrDefault() is not { } current)
            return null;

        var streak = new FailureStreak(current.Count, current.StartedAt).Observe(item.State, current.CheckedAt);
        var result = await db.Database.SqlQuery<bool>($"""
            WITH decision AS (
                SELECT {streak.Count} >= {EndpointHealthPolicy.MinimumFailures}
                   AND {current.CheckedAt} - {streak.StartedAt} >= {EndpointHealthPolicy.MinimumDuration} AS disable
            )
            UPDATE webhook_endpoints
            SET failure_streak_count = {streak.Count}, failure_streak_started_at = {streak.StartedAt},
                enabled = NOT decision.disable,
                disabled_at = CASE WHEN decision.disable THEN {current.CheckedAt} END,
                disabled_reason = CASE WHEN decision.disable THEN {WebhookEndpointDisabled.ConsecutiveFailures} END
            FROM decision
            WHERE tenant_id = {item.TenantId} AND id = {endpointId} AND enabled
            RETURNING NOT enabled AS "Value"
            """).ToListAsync();
        var disabled = result.Single();
        if (disabled != EndpointHealthPolicy.ShouldDisable(streak, current.CheckedAt))
            throw new InvalidOperationException("Inconsistent endpoint health decision.");
        if (!disabled)
            return null;

        return new IntegrationEvent(WebhookEndpointDisabled.EventId(endpointId, current.CheckedAt),
            WebhookEndpointDisabled.EventType, WebhookEndpointDisabled.Version,
            item.TenantId, endpointId, current.CheckedAt.UtcTicks, current.CheckedAt, null, item.Id.ToString("D"),
            WebhookEndpointDisabled.Payload(endpointId, current.CheckedAt), catalog);
    }

    private sealed record HealthRow(int Count, DateTimeOffset? StartedAt, DateTimeOffset CheckedAt);

    private static async Task<bool> SaveReservedAsync(PaymentsDbContext db, WebhookDelivery item, Guid owner)
    {
        // Check the deadline after acquiring the row, even if another transaction delayed the write.
        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH reserved AS (
                SELECT id FROM webhook_deliveries
                WHERE tenant_id = {item.TenantId} AND id = {item.Id} AND locked_by = {owner}
                  AND endpoint_id IS NOT DISTINCT FROM {item.EndpointId}
                FOR UPDATE
            )
            UPDATE webhook_deliveries
            SET state = {item.State.ToString()}, attempts = {item.Attempts},
                next_attempt_at = {item.NextAttemptAtUtc}, last_result = {item.LastResult?.ToString()},
                updated_at = {item.UpdatedAtUtc}, locked_by = NULL, locked_until = NULL
            WHERE tenant_id = {item.TenantId} AND id = (SELECT id FROM reserved)
              AND state = 'Pending' AND locked_by = {owner} AND locked_until > clock_timestamp()
            """, CancellationToken.None);
        return updated == 1;
    }

    private sealed record PendingRow(Guid Id, Guid? EndpointId, string EventId, string DestinationUrl, byte[] Body, int Attempts,
        DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset NextAttemptAt)
    {
        public WebhookDelivery Restore(Guid tenantId) =>
            WebhookDelivery.RestorePending(Id, tenantId, EventId, DestinationUrl, Body, Attempts,
                CreatedAt, UpdatedAt, NextAttemptAt, EndpointId);
    }
}
