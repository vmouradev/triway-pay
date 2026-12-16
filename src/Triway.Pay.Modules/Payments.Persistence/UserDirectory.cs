using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class UserDirectory(DbContextOptions<PaymentsDbContext> options) : IUserDirectory
{
    public async Task<UserIdentity?> ResolveAsync(string issuer, string subject, CancellationToken ct = default)
    {
        await using var db = new PaymentsDbContext(options);
        var row = await db.Database.SqlQuery<Membership>($"""
            SELECT m.tenant_id AS "TenantId", m.user_id AS "UserId", m.roles AS "Roles"
            FROM user_membership m JOIN tenants t ON t.id = m.tenant_id
            WHERE m.issuer = {issuer} AND m.subject = {subject}
              AND m.status = 'Active' AND t.status = 'Active'
            """).SingleOrDefaultAsync(ct);

        if (row is null)
            return null;

        var roles = new List<UserRole>();
        foreach (var name in row.Roles)
        {
            if (!Enum.TryParse<UserRole>(name, out var role) || !Enum.IsDefined(role) || role.ToString() != name)
                return null;
            roles.Add(role);
        }
        return new UserIdentity(new(row.TenantId), row.UserId, roles);
    }

    private sealed record Membership(Guid TenantId, Guid UserId, string[] Roles);
}

public sealed class DevelopmentUserSeed(DbContextOptions<PaymentsDbContext> options)
{
    public async Task SeedAsync(string issuer, string subject, Guid tenant, Guid user, CancellationToken ct)
    {
        await using var db = new PaymentsDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan) VALUES ({tenant}, 'Active', 'localdev')
            ON CONFLICT (id) DO NOTHING
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO user_membership (issuer, subject, tenant_id, user_id, roles, status)
            SELECT {issuer}, {subject}, id, {user}, ARRAY['Viewer'], 'Active'
            FROM tenants WHERE id = {tenant} AND plan = 'localdev'
            ON CONFLICT (issuer, subject) DO NOTHING
            """, ct);
        await transaction.CommitAsync(ct);
    }
}
