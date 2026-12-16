using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class WebhookSecretStore(DbContextOptions<PaymentsDbContext> options,
    WebhookSecretCipher cipher, TimeProvider clock) : IWebhookSecretStore
{
    private enum Issuance { Initial, Rotation }

    private readonly DbContextOptions<PaymentsDbContext> _options =
        new DbContextOptionsBuilder<PaymentsDbContext>(options).EnableSensitiveDataLogging(false).Options;

    public Task<IssuedWebhookSecret> CreateAsync(Guid tenantId, Guid endpointId,
        CancellationToken cancellationToken = default) =>
        IssueAsync(tenantId, endpointId, Issuance.Initial, cancellationToken);

    public Task<IssuedWebhookSecret> RotateAsync(Guid tenantId, Guid endpointId,
        CancellationToken cancellationToken = default) =>
        IssueAsync(tenantId, endpointId, Issuance.Rotation, cancellationToken);

    private async Task<IssuedWebhookSecret> IssueAsync(Guid tenantId, Guid endpointId, Issuance issuance,
        CancellationToken cancellationToken)
    {
        var keyId = Guid.NewGuid().ToString("N");
        var secret = RandomNumberGenerator.GetBytes(32);
        try
        {
            var envelope = await cipher.EncryptAsync(tenantId, endpointId, keyId, secret, cancellationToken);
            await using var db = new PaymentsDbContext(_options);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await LockEndpointAsync(db, tenantId, endpointId, cancellationToken);
            var previous = await db.Database.SqlQuery<DateTimeOffset?>($"""
                SELECT max(created_at) AS "Value" FROM webhook_endpoint_secrets
                WHERE tenant_id = {tenantId} AND endpoint_id = {endpointId}
                """).SingleAsync(cancellationToken);
            if (previous.HasValue != (issuance == Issuance.Rotation))
                throw new InvalidOperationException("Invalid webhook secret transition.");
            // Cada chave valida custa um unwrap no KEK por entrega; o teto limita o abuso da rotacao.
            var valid = await ValidKeys(db, tenantId, endpointId).CountAsync(cancellationToken);
            if (valid >= WebhookSecretPolicy.MaxValidKeys)
                throw new WebhookSecretLimitException();

            var now = clock.GetUtcNow();
            var fraction = now.Ticks % TimeSpan.TicksPerMicrosecond;
            var createdAt = fraction == 0 ? now : now.AddTicks(TimeSpan.TicksPerMicrosecond - fraction);
            if (previous.HasValue && createdAt <= previous.Value)
                createdAt = previous.Value.AddMicroseconds(1);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO webhook_endpoint_secrets
                    (tenant_id, endpoint_id, key_id, ciphertext, nonce, tag, wrapped_dek, kek_id, created_at)
                VALUES ({tenantId}, {endpointId}, {keyId}, {envelope.Ciphertext}, {envelope.Nonce},
                    {envelope.Tag}, {envelope.WrappedDek}, {envelope.KekId}, {createdAt})
                """, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new IssuedWebhookSecret(keyId, secret);
        }
        catch (Exception error)
        {
            CryptographicOperations.ZeroMemory(secret);
            if (error is DbException)
                throw new WebhookSecretException();
            throw;
        }
    }

    public async Task<WebhookKey[]> ListValidKeysAsync(Guid tenantId, Guid endpointId,
        CancellationToken cancellationToken = default)
    {
        await using var db = new PaymentsDbContext(_options);
        var rows = await ValidKeys(db, tenantId, endpointId)
            .OrderByDescending(row => row.CreatedAt).ToListAsync(cancellationToken);
        var keys = new WebhookKey[rows.Count];
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            keys[i] = await cipher.DecryptAsync(tenantId, endpointId, row.KeyId,
                new(row.Ciphertext, row.Nonce, row.Tag, row.WrappedDek, row.KekId), cancellationToken);
        }
        return keys;
    }

    public async Task<bool> HasValidKeyAsync(Guid tenantId, Guid endpointId, string? keyId,
        CancellationToken cancellationToken = default)
    {
        await using var db = new PaymentsDbContext(_options);
        var keys = ValidKeys(db, tenantId, endpointId);
        return await keys.AnyAsync(row => keyId == null || row.KeyId == keyId, cancellationToken);
    }

    // The last key issued at or before the cutoff has no successor before or at that cutoff.
    // Retired successors still determine the boundary.
    private static IQueryable<SecretRow> ValidKeys(PaymentsDbContext db, Guid tenantId, Guid endpointId) =>
        db.Database.SqlQuery<SecretRow>($"""
            SELECT key_id AS "KeyId", created_at AS "CreatedAt", ciphertext AS "Ciphertext",
                nonce AS "Nonce", tag AS "Tag", wrapped_dek AS "WrappedDek", kek_id AS "KekId"
            FROM webhook_endpoint_secrets
            WHERE tenant_id = {tenantId} AND endpoint_id = {endpointId} AND retired_at IS NULL
              AND created_at >= COALESCE((
                  SELECT max(k.created_at) FROM webhook_endpoint_secrets k
                  WHERE k.tenant_id = {tenantId} AND k.endpoint_id = {endpointId}
                    AND k.created_at <= statement_timestamp() - make_interval(secs => {WebhookSecretPolicy.MaxOverlap.TotalSeconds})
              ), '-infinity'::timestamptz)
            """);

    public async Task<RetireSecretOutcome> RetireAsync(Guid tenantId, Guid endpointId, string keyId,
        RetirementRequest mode,
        CancellationToken cancellationToken = default)
    {
        await using var db = new PaymentsDbContext(_options);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockEndpointAsync(db, tenantId, endpointId, cancellationToken);
        var row = await db.Database.SqlQuery<RetirementRow>($"""
            SELECT s.created_at AS "CreatedAt", statement_timestamp() AS "CheckedAt",
                (SELECT min(k.created_at) FROM webhook_endpoint_secrets k
                 WHERE k.tenant_id = s.tenant_id AND k.endpoint_id = s.endpoint_id
                   AND k.created_at > s.created_at) AS "SupersededAt"
            FROM webhook_endpoint_secrets s
            WHERE s.tenant_id = {tenantId} AND s.endpoint_id = {endpointId}
              AND s.key_id = {keyId} AND s.retired_at IS NULL
            """).SingleOrDefaultAsync(cancellationToken);
        if (row is null)
            return RetireSecretOutcome.NotFound;
        var secret = new WebhookSecret(keyId, row.CreatedAt, null, row.SupersededAt);
        if (!secret.CanVerify(row.CheckedAt))
            return RetireSecretOutcome.Expired;

        if (!secret.CanRetire(row.CheckedAt, mode))
            return RetireSecretOutcome.Conflict;

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE webhook_endpoint_secrets SET retired_at = GREATEST({row.CheckedAt}, created_at), retired_mode = {mode.ToString()}
            WHERE tenant_id = {tenantId} AND endpoint_id = {endpointId} AND key_id = {keyId}
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return RetireSecretOutcome.Retired;
    }

    private static async Task LockEndpointAsync(PaymentsDbContext db, Guid tenantId, Guid endpointId,
        CancellationToken cancellationToken)
    {
        var endpoints = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM webhook_endpoints
            WHERE tenant_id = {tenantId} AND id = {endpointId} FOR UPDATE
            """).ToListAsync(cancellationToken);
        if (endpoints.Count == 0)
            throw new InvalidOperationException("Webhook endpoint unavailable.");
    }

    private sealed record RetirementRow(DateTimeOffset CreatedAt, DateTimeOffset CheckedAt, DateTimeOffset? SupersededAt);

    private sealed record SecretRow(string KeyId, DateTimeOffset CreatedAt,
        byte[] Ciphertext, byte[] Nonce, byte[] Tag,
        byte[] WrappedDek, string KekId)
    {
        public override string ToString() => "SecretRow [REDACTED]";
    }
}
