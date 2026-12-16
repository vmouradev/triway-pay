using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class DeliveryManagementStore(DbContextOptions<PaymentsDbContext> options) : IDeliveryManagementStore
{
    private static readonly string[] TerminalStates = Enum.GetValues<WebhookDeliveryState>()
        .Where(RedeliveryPolicy.IsTerminal).Select(state => state.ToString()).ToArray();

    private const string Summary = """
        id AS "Id", event_id AS "EventId", state AS "State", attempts AS "Attempts",
        next_attempt_at AS "NextAttemptAt", last_result AS "LastResult", redelivery_count AS "RedeliveryCount",
        created_at AS "CreatedAt", updated_at AS "UpdatedAt"
        """;

    public async Task<IReadOnlyList<DeliverySummary>?> ListAsync(Guid tenant, Guid endpoint, WebhookDeliveryState? state,
        DeliveryPosition? after, int take, CancellationToken ct)
    {
        await using var db = new PaymentsDbContext(options);
        var query = db.Database.SqlQueryRaw<DeliverySummary>(
            "SELECT " + Summary + " FROM webhook_deliveries WHERE tenant_id = {0} AND endpoint_id = {1}",
            tenant, endpoint);
        if (state.HasValue)
        {
            var name = state.Value.ToString();
            query = query.Where(row => row.State == name);
        }
        if (after != null)
            query = query.Where(row => EF.Functions.LessThan(ValueTuple.Create(row.CreatedAt, row.Id),
                ValueTuple.Create(after.CreatedAt, after.Id)));

        var rows = await query.OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
            .Take(take).ToListAsync(ct);
        if (rows.Count == 0 && !await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM webhook_endpoints WHERE tenant_id = {tenant} AND id = {endpoint}
            """).AnyAsync(ct))
            return null;
        return rows;
    }

    public async Task<RedeliveryResult> RedeliverAsync(Guid tenant, Guid endpoint, Guid delivery, CancellationToken ct)
    {
        await using var db = new PaymentsDbContext(options);
        const string restart = """
            WITH terminal AS (
                SELECT created_at FROM webhook_deliveries
                WHERE tenant_id = {0} AND endpoint_id = {1} AND id = {2}
                  AND state = ANY({3}) AND redelivery_count < {4}
                FOR UPDATE
            ), instant AS (
                SELECT GREATEST(clock_timestamp(), terminal.created_at) AS at_utc
                FROM terminal CROSS JOIN webhook_endpoints AS endpoint
                WHERE endpoint.tenant_id = {0} AND endpoint.id = {1} AND endpoint.enabled
                FOR SHARE OF endpoint
            )
            UPDATE webhook_deliveries
            SET state = 'Pending', attempts = 0, last_result = NULL, next_attempt_at = instant.at_utc,
                updated_at = instant.at_utc, locked_by = NULL, locked_until = NULL,
                redelivery_count = redelivery_count + 1, last_redelivery_at = instant.at_utc
            FROM instant
            WHERE tenant_id = {0} AND endpoint_id = {1} AND id = {2}
            RETURNING
            """ + " " + Summary;
        var rows = await db.Database.SqlQueryRaw<DeliverySummary>(restart, tenant, endpoint, delivery,
            TerminalStates, RedeliveryPolicy.MaxRedeliveries).ToListAsync(ct);
        if (rows.SingleOrDefault() is { } updated)
            return RedeliveryResult.Accepted(updated);

        var visible = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM webhook_deliveries
            WHERE tenant_id = {tenant} AND endpoint_id = {endpoint} AND id = {delivery}
            """).AnyAsync(ct);
        return visible ? RedeliveryResult.Conflict : RedeliveryResult.NotFound;
    }
}
