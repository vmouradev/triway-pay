using Microsoft.EntityFrameworkCore;
using Npgsql;
using Triway.Pay.Modules.Audit;
using Triway.Pay.Modules.Audit.Application;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class ApiClientRotationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private readonly TenantId tenant = new(Guid.NewGuid());
    private readonly DevelopmentCommitmentKey key = new();

    private async Task<ApiClientIssuer> CreateIssuer(PaymentsDbContext db)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO tenants (id, status, plan) VALUES ({tenant.Value}, 'Active', 'test')");
        return new(new ApiCredentialStore(fixture.Options, key), TimeProvider.System);
    }

    [Fact]
    public async Task OneWinnerAndOneAuditedSuccessorEvenUnderContention()
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        var issuer = await CreateIssuer(db);
        var actor = Guid.NewGuid();
        var original = await issuer.IssueAsync(tenant, [Scopes.PaymentsRead], actor: actor);
        var id = original.Client.ClientId;
        Assert.Equal(RotationOutcome.NotFound, (await issuer.RotateAsync(new(Guid.NewGuid()), id)).Outcome);
        var grace = TimeSpan.FromHours(2);
        var results = await Task.WhenAll(issuer.RotateAsync(tenant, id, grace, actor: actor),
            issuer.RotateAsync(tenant, id, grace, actor: actor));
        var next = Assert.Single(results, r => r.Outcome == RotationOutcome.Rotated).Issued!.Client.ClientId;
        Assert.Null(Assert.Single(results, r => r.Outcome == RotationOutcome.Conflict).Issued);
        Assert.Equal(2, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM api_clients WHERE tenant_id = {tenant.Value}
            """).SingleAsync());
        Assert.True(await db.Database.SqlQuery<bool>($"""
            SELECT a.revoked_at = b.created_at + interval '2 hours' AND b.revoked_at IS NULL
                AND a.scopes = b.scopes AND a.key_hash <> b.key_hash AS "Value"
            FROM api_clients a JOIN api_clients b ON a.tenant_id = b.tenant_id
            WHERE a.tenant_id = {tenant.Value} AND a.client_id = {id} AND b.client_id = {next}
            """).SingleAsync());
        Assert.True(await issuer.RevokeAsync(tenant, id, actor: actor));
        Assert.False(await issuer.RevokeAsync(tenant, id, actor: actor));
        var pseudonym = AuditIngestion.TenantPseudonym(tenant.Value, key);
        var events = await db.Database.SqlQuery<string>($"""
            SELECT a.kind AS "Value" FROM api_client_audit a JOIN audit_log_events l USING (event_id)
            WHERE a.tenant_id = {tenant.Value} AND l.tenant = {pseudonym} AND a.actor_id = {actor}
              AND a.client_id = {id} AND (a.kind <> 'ApiClientRotated'
                OR (a.new_client_id = {next} AND a.grace_ticks = {grace.Ticks}))
            ORDER BY l.seq
            """).ToListAsync();
        Assert.Equal(["ApiClientIssued", "ApiClientRotated", "ApiClientRevoked"], events);
    }

    [Fact]
    public async Task FailedDetailInsertRollsBackCredentialsAndAuditLeaves()
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        var issuer = await CreateIssuer(db);
        var original = await issuer.IssueAsync(tenant, [Scopes.PaymentsRead]);
        var id = original.Client.ClientId;
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE api_client_audit ADD CONSTRAINT fail_detail CHECK (false) NOT VALID");
        try
        {
            await Assert.ThrowsAsync<PostgresException>(() => issuer.RotateAsync(tenant, id));
            await Assert.ThrowsAsync<PostgresException>(() => issuer.RevokeAsync(tenant, id));
            await Assert.ThrowsAsync<PostgresException>(() => issuer.IssueAsync(tenant, [Scopes.PaymentsRead]));
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE api_client_audit DROP CONSTRAINT fail_detail");
        }
        Assert.True(await db.Database.SqlQuery<bool>($"""
            SELECT revoked_at IS NULL AND client_id = {id} AS "Value" FROM api_clients WHERE tenant_id = {tenant.Value}
            """).SingleAsync());
        var pseudonym = AuditIngestion.TenantPseudonym(tenant.Value, key);
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM audit_log_events WHERE tenant = {pseudonym}
            """).SingleAsync());
    }
}
