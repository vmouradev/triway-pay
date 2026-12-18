using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Triway.Pay.Modules.Audit;
using Triway.Pay.Modules.Audit.Application;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class ApiCredentialStore(
    DbContextOptions<PaymentsDbContext> options, IAuditCommitmentKey auditKey,
    UsageRecordingThrottle? usageThrottle = null) : IApiCredentialStore
{
    private readonly UsageRecordingThrottle usage = usageThrottle ?? new();
    private readonly PooledReads reads = new(options);

    public async Task<StoredApiCredential?> FindByClientIdAsync(Guid clientId, CancellationToken ct)
    {
        await using var lease = await reads.LeaseAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT c.tenant_id, c.key_hash, c.scopes, c.revoked_at, t.status
            FROM api_clients c JOIN tenants t ON t.id = c.tenant_id
            WHERE c.client_id = $1
            """, lease.Connection) { Parameters = { new() { Value = clientId } } };
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, ct);
        if (!await reader.ReadAsync(ct))
            return null;

        var row = new CredentialRow
        {
            TenantId = reader.GetGuid(0),
            KeyHash = reader.GetFieldValue<byte[]>(1),
            Scopes = reader.GetFieldValue<string[]>(2),
            RevokedAt = reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3),
            Status = reader.GetString(4)
        };

        var tenantId = new TenantId(row.TenantId);
        var status = row.Status == nameof(TenantStatus.Active) ? TenantStatus.Active : TenantStatus.Suspended;
        var client = new ApiClient(tenantId, clientId, clientId.ToString("N"), row.Scopes, row.RevokedAt);
        return new(client, new Tenant(tenantId, status), row.KeyHash);
    }

    public async Task InsertAsync(ApiClient client, byte[] keyHash, DateTimeOffset createdAt, CancellationToken ct,
        Guid? actor = null)
    {
        if (client.RevokedAtUtc is not null)
            throw new ArgumentException("Um cliente já revogado não pode ser inserido.", nameof(client));
        await using var db = new PaymentsDbContext(options);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await InsertAsync(db, client, keyHash, createdAt, ct);
        await AuditAsync(db, new(client.TenantId.Value, client.ClientId, "ApiClientIssued", createdAt, actor), ct);
        await tx.CommitAsync(ct);
    }

    public async Task<bool> InsertLimitedAsync(ApiClient client, byte[] keyHash, DateTimeOffset createdAt,
        int maxActive, CancellationToken ct, Guid? actor = null)
    {
        if (client.RevokedAtUtc is not null)
            throw new ArgumentException("Um cliente já revogado não pode ser inserido.", nameof(client));
        await using var db = new PaymentsDbContext(options);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockTenantAsync(db, client.TenantId, ct);
        if (await CountActiveAsync(db, client.TenantId, createdAt, ct) >= maxActive)
            return false;

        await InsertAsync(db, client, keyHash, createdAt, ct);
        await AuditAsync(db, new(client.TenantId.Value, client.ClientId, "ApiClientIssued", createdAt, actor), ct);
        await tx.CommitAsync(ct);
        return true;
    }

    // NO KEY UPDATE serializa emissões e rotações do tenant sem bloquear a chave estrangeira de outras inserções.
    private static async Task LockTenantAsync(PaymentsDbContext db, TenantId tenant, CancellationToken ct)
    {
        var locked = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM tenants WHERE id = {tenant.Value} FOR NO KEY UPDATE
            """).ToListAsync(ct);
        if (locked.Count != 1)
            throw new InvalidOperationException("Tenant inexistente.");
    }

    private static Task<int> CountActiveAsync(PaymentsDbContext db, TenantId tenant, DateTimeOffset now,
        CancellationToken ct) => db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM api_clients
            WHERE tenant_id = {tenant.Value} AND (revoked_at IS NULL OR revoked_at > {now})
            """).SingleAsync(ct);

    private static Task InsertAsync(PaymentsDbContext db, ApiClient client, byte[] keyHash,
        DateTimeOffset createdAt, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO api_clients (tenant_id, client_id, key_hash, scopes, created_at)
            VALUES ({client.TenantId.Value}, {client.ClientId}, {keyHash}, {client.Scopes.ToArray()}, {createdAt})
            """, ct);

    public async Task<RotationOutcome> RotateAsync(TenantId tenantId, Guid clientId,
        Func<ApiClient, RotationDecision> decide, CancellationToken ct, Guid? actor = null, int? maxActive = null)
    {
        await using var db = new PaymentsDbContext(options);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Mesma ordem de bloqueio da emissão limitada (tenant antes da credencial), sem deadlock.
        if (maxActive is not null)
            await LockTenantAsync(db, tenantId, ct);
        var rows = await db.Database.SqlQuery<RotationRow>($"""
            SELECT scopes AS "Scopes", revoked_at AS "RevokedAt" FROM api_clients
            WHERE tenant_id = {tenantId.Value} AND client_id = {clientId} FOR UPDATE
            """).ToListAsync(ct);
        if (rows.SingleOrDefault() is not { } row)
            return RotationOutcome.NotFound;

        var decision = decide(new(tenantId, clientId, clientId.ToString("N"), row.Scopes, row.RevokedAt));
        if (decision.Outcome != RotationOutcome.Rotated)
            return decision.Outcome;

        var change = decision.Replacement ?? throw new InvalidOperationException();
        // Com graça zero a antiga deixa de estar ativa no mesmo instante: o total não aumenta.
        if (maxActive is { } max && change.Grace > TimeSpan.Zero &&
            await CountActiveAsync(db, tenantId, change.CreatedAt, ct) >= max)
            return RotationOutcome.LimitReached;
        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE api_clients SET revoked_at = {change.CreatedAt + change.Grace}
            WHERE tenant_id = {tenantId.Value} AND client_id = {clientId} AND revoked_at IS NULL
              AND tenant_id = {change.Client.TenantId.Value} AND scopes @> {change.Client.Scopes.ToArray()}
              AND scopes <@ {change.Client.Scopes.ToArray()}
            """, ct);
        if (updated != 1)
            return RotationOutcome.Conflict;

        await InsertAsync(db, change.Client, change.KeyHash, change.CreatedAt, ct);
        await AuditAsync(db, new(tenantId.Value, clientId, "ApiClientRotated", change.CreatedAt, actor,
            change.Client.ClientId, change.Grace.Ticks), ct);
        await tx.CommitAsync(ct);
        return RotationOutcome.Rotated;
    }

    public async Task<bool> RevokeAsync(TenantId tenantId, Guid clientId, DateTimeOffset revokedAt,
        CancellationToken ct, Guid? actor = null)
    {
        await using var db = new PaymentsDbContext(options);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE api_clients SET revoked_at = {revokedAt}
            WHERE tenant_id = {tenantId.Value} AND client_id = {clientId}
              AND (revoked_at IS NULL OR revoked_at > {revokedAt})
            """, ct);
        if (updated == 0)
            return false;
        await AuditAsync(db, new(tenantId.Value, clientId, "ApiClientRevoked", revokedAt, actor), ct);
        await tx.CommitAsync(ct);
        return true;
    }

    // SKIP LOCKED: uma rotação em andamento nunca atrasa a autenticação; o registro de uso é só informativo.
    public async Task RecordUseAsync(TenantId tenantId, Guid clientId, DateTimeOffset now, CancellationToken ct)
    {
        if (!usage.TryAcquire(tenantId, clientId, now))
            return;

        await using var db = new PaymentsDbContext(options);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE api_clients SET last_used_at = {now}
            WHERE (tenant_id, client_id) IN (
                SELECT tenant_id, client_id FROM api_clients
                WHERE tenant_id = {tenantId.Value} AND client_id = {clientId}
                  AND (last_used_at IS NULL OR last_used_at < {now - UsageRecordingThrottle.Window})
                FOR UPDATE SKIP LOCKED)
            """, ct);
    }

    private async Task AuditAsync(PaymentsDbContext db, ApiClientAudit entry, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await PostgresAuditLogStore.AppendAsync(db, entry.Map(id, auditKey), ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO api_client_audit (event_id, tenant_id, client_id, kind, occurred_at, actor_id,
                                          new_client_id, grace_ticks)
            VALUES ({id}, {entry.TenantId}, {entry.ClientId}, {entry.Kind}, {entry.OccurredAt}, {entry.ActorId},
                    {entry.NewClientId}, {entry.GraceTicks})
            """, ct);
    }

    private sealed record RotationRow(string[] Scopes, DateTimeOffset? RevokedAt);

    private sealed class CredentialRow
    {
        public Guid TenantId { get; init; }
        public required byte[] KeyHash { get; init; }
        public required string[] Scopes { get; init; }
        public DateTimeOffset? RevokedAt { get; init; }
        public required string Status { get; init; }
    }
}
