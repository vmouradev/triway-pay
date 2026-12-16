using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class PostgresTenantDirectory(DbContextOptions<PaymentsDbContext> options) : ITenantDirectory
{
    public async Task<IReadOnlyList<TenantId>> ListActiveTenantIdsAsync(TenantId? after, int limit, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        await using var db = new PaymentsDbContext(options);
        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM tenants
            WHERE status = {nameof(TenantStatus.Active)} AND id > {after?.Value ?? Guid.Empty}
            ORDER BY id LIMIT {limit}
            """).ToListAsync(ct);
        return ids.Select(id => new TenantId(id)).ToArray();
    }
}
