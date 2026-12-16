using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class WebhookEndpointStore(DbContextOptions<PaymentsDbContext> options) : IWebhookEndpointStore
{
    public async Task<int> CountAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        await using var db = new PaymentsDbContext(options);
        return await CountAsync(db, tenantId, cancellationToken);
    }

    private static Task<int> CountAsync(PaymentsDbContext db, Guid tenantId, CancellationToken ct) =>
        db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM webhook_endpoints WHERE tenant_id = {tenantId}
            """).SingleAsync(ct);

    public async Task<IReadOnlyList<WebhookEndpoint>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        await using var db = new PaymentsDbContext(options);
        var rows = await Query(db, tenantId).OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
            .Take(100).ToListAsync(cancellationToken);
        return rows.Select(row => row.Restore(tenantId)).ToArray();
    }

    public async Task<WebhookEndpoint?> FindAsync(Guid tenantId, Guid endpointId, CancellationToken cancellationToken = default)
    {
        await using var db = new PaymentsDbContext(options);
        var row = await Query(db, tenantId).SingleOrDefaultAsync(row => row.Id == endpointId, cancellationToken);
        return row?.Restore(tenantId);
    }

    public async Task<WebhookEndpoint?> EnableAsync(Guid tenantId, Guid endpointId, CancellationToken ct)
    {
        await using var db = new PaymentsDbContext(options);
        var rows = await db.Database.SqlQuery<EndpointRow>($"""
            UPDATE webhook_endpoints
            SET enabled = true, disabled_at = NULL, disabled_reason = NULL,
                failure_streak_count = CASE WHEN enabled THEN failure_streak_count ELSE 0 END,
                failure_streak_started_at = CASE WHEN enabled THEN failure_streak_started_at END
            WHERE tenant_id = {tenantId} AND id = {endpointId}
            RETURNING id AS "Id", url AS "Url", event_types AS "EventTypes", enabled AS "Enabled",
                      created_at AS "CreatedAt", disabled_at AS "DisabledAt", disabled_reason AS "DisabledReason"
            """).ToListAsync(ct);
        return rows.SingleOrDefault()?.Restore(tenantId);
    }

    private static IQueryable<EndpointRow> Query(PaymentsDbContext db, Guid tenantId) =>
        db.Database.SqlQuery<EndpointRow>($"""
            SELECT id AS "Id", url AS "Url", event_types AS "EventTypes", enabled AS "Enabled", created_at AS "CreatedAt",
                   disabled_at AS "DisabledAt", disabled_reason AS "DisabledReason"
            FROM webhook_endpoints WHERE tenant_id = {tenantId}
            """);

    public async Task<bool> TryAddAsync(WebhookEndpoint endpoint, int limit, CancellationToken cancellationToken = default)
    {
        await using var db = new PaymentsDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT id FROM tenants WHERE id = {endpoint.TenantId} FOR NO KEY UPDATE
            """, cancellationToken);
        if (await CountAsync(db, endpoint.TenantId, cancellationToken) >= limit)
            return false;
        await InsertAsync(db, endpoint, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task AddAsync(WebhookEndpoint endpoint, CancellationToken cancellationToken = default)
    {
        await using var db = new PaymentsDbContext(options);
        await InsertAsync(db, endpoint, cancellationToken);
    }

    private static async Task InsertAsync(PaymentsDbContext db, WebhookEndpoint endpoint, CancellationToken cancellationToken)
    {
        if (!endpoint.Enabled)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO webhook_endpoints (tenant_id, id, url, event_types, enabled, created_at, disabled_at)
                VALUES ({endpoint.TenantId}, {endpoint.Id}, {endpoint.Url}, {endpoint.EventTypes.ToArray()},
                    false, {endpoint.CreatedAtUtc}, {endpoint.CreatedAtUtc})
                """, cancellationToken);
            return;
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO webhook_endpoints (tenant_id, id, url, event_types, enabled, created_at)
            VALUES ({endpoint.TenantId}, {endpoint.Id}, {endpoint.Url}, {endpoint.EventTypes.ToArray()},
                {endpoint.Enabled}, {endpoint.CreatedAtUtc})
            """, cancellationToken);
    }

    public async Task<IReadOnlyList<WebhookEndpoint>> ListEnabledForEventAsync(Guid tenantId, string eventType,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        await using var db = new PaymentsDbContext(options);
        var rows = await db.Database.SqlQuery<EndpointRow>($"""
            SELECT id AS "Id", url AS "Url", event_types AS "EventTypes", enabled AS "Enabled", created_at AS "CreatedAt",
                   disabled_at AS "DisabledAt", disabled_reason AS "DisabledReason"
            FROM webhook_endpoints
            WHERE tenant_id = {tenantId} AND enabled AND {eventType} = ANY(event_types)
            ORDER BY id
            """).ToListAsync(cancellationToken);
        var valid = new List<WebhookEndpoint>(rows.Count);
        foreach (var row in rows)
        {
            try
            {
                valid.Add(row.Restore(tenantId));
            }
            catch (ArgumentException)
            {
                // Linha corrompida (inserida fora do domínio) não pode travar o outbox de todo o tenant.
            }
        }
        return valid;
    }

    private sealed record EndpointRow(Guid Id, string Url, string[] EventTypes, bool Enabled, DateTimeOffset CreatedAt,
        DateTimeOffset? DisabledAt, string? DisabledReason)
    {
        public WebhookEndpoint Restore(Guid tenantId) =>
            WebhookEndpoint.Restore(Id, tenantId, Url, EventTypes, Enabled, CreatedAt, DisabledAt, DisabledReason);
    }
}
