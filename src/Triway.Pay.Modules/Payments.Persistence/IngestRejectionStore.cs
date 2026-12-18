using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class IngestRejectionStore(DbContextOptions<PaymentsDbContext> options, TimeProvider clock)
    : IIngestRejectionStore
{
    public async Task RecordAsync(TenantId tenantId, Guid paymentId, string reason, CancellationToken cancellationToken)
    {
        await using var db = new PaymentsDbContext(options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO payment_ingest_rejections (tenant_id, payment_id, reason, rejected_at)
            VALUES ({tenantId.Value}, {paymentId}, {reason}, {clock.GetUtcNow().ToUniversalTime()})
            ON CONFLICT (tenant_id, payment_id) DO NOTHING
            """, cancellationToken);
    }

    public async Task<bool> ContainsAsync(TenantId tenantId, Guid paymentId, CancellationToken cancellationToken)
    {
        await using var db = new PaymentsDbContext(options);
        return await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM payment_ingest_rejections
                           WHERE tenant_id = {tenantId.Value} AND payment_id = {paymentId}) AS "Value"
            """).SingleAsync(cancellationToken);
    }
}
