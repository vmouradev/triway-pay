using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class ProviderEventStore(DbContextOptions<PaymentsDbContext> options) : IProviderEventStore
{
    public async Task ReleaseAsync(string provider, Guid eventId, CancellationToken ct)
    {
        await using var db = new PaymentsDbContext(options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM provider_events WHERE provider = {provider} AND event_id = {eventId}
            """, ct);
    }

    public async Task<Guid?> AcceptAsync(string provider, Guid eventId, TenantId tenant, Guid accountId,
        string operationKey, CancellationToken ct)
    {
        await using var db = new PaymentsDbContext(options);
        var payment = await db.Database.SqlQuery<Guid?>($"""
            SELECT a.payment_id AS "Value"
            FROM payment_attempts a JOIN tenants t ON t.id = a.tenant_id
            WHERE a.tenant_id = {tenant.Value} AND t.status = 'Active'
              AND a.provider_account_id = {accountId} AND a.operation_key = {operationKey}
            """).SingleOrDefaultAsync(ct);
        if (payment is null)
            return null;

        var accepted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO provider_events (provider, event_id) VALUES ({provider}, {eventId})
            ON CONFLICT DO NOTHING
            """, ct);
        return accepted == 1 ? payment : null;
    }
}
