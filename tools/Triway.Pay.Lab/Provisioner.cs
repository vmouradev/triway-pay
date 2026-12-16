using System.Security.Cryptography;
using Npgsql;

namespace Triway.Pay.Lab;

/// <summary>
/// Semeia tenants e credenciais SINTÉTICOS no banco dedicado do laboratório, o mesmo caminho SQL já documentado em
/// docs/operations/04-app-local.md (a API não tem emissão inicial). O token vive só em memória e nunca é gravado.
/// </summary>
public interface IProvisioner
{
    Task<(Guid ClientId, string Token)> IssueAsync(Guid tenant, string plan, IReadOnlyList<string> scopes, CancellationToken ct);
}

public sealed class Provisioner(string connection) : IProvisioner, IAsyncDisposable
{
    private readonly NpgsqlDataSource _source = NpgsqlDataSource.Create(connection);
    private readonly List<Guid> _issued = [];

    public async Task<(Guid ClientId, string Token)> IssueAsync(Guid tenant, string plan, IReadOnlyList<string> scopes, CancellationToken ct)
    {
        var clientId = Guid.NewGuid();
        var secret = RandomNumberGenerator.GetBytes(32);
        await using (var cmd = _source.CreateCommand("INSERT INTO tenants (id, status, plan) VALUES (@t, 'Active', @plan) ON CONFLICT (id) DO NOTHING"))
        {
            cmd.Parameters.AddWithValue("t", tenant);
            cmd.Parameters.AddWithValue("plan", plan);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await using (var cmd = _source.CreateCommand("""
            INSERT INTO api_clients (tenant_id, client_id, key_hash, scopes, created_at)
            SELECT id, @c, @h, @s, now() FROM tenants WHERE id = @t AND status = 'Active'
            """))
        {
            cmd.Parameters.AddWithValue("t", tenant);
            cmd.Parameters.AddWithValue("c", clientId);
            cmd.Parameters.AddWithValue("h", SHA256.HashData(secret));
            cmd.Parameters.AddWithValue("s", scopes.ToArray());
            if (await cmd.ExecuteNonQueryAsync(ct) != 1)
                throw new InvalidOperationException("Tenant do laboratorio nao esta ativo.");
        }
        _issued.Add(clientId);
        var encoded = Convert.ToBase64String(secret).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return (clientId, $"tpk_{clientId:N}_{encoded}");
    }

    /// <summary>Revoga as credenciais que este processo semeou (higiene; os dados ficam para inspeção).</summary>
    public async Task RevokeIssuedAsync(CancellationToken ct)
    {
        if (_issued.Count == 0)
            return;
        await using var cmd = _source.CreateCommand("UPDATE api_clients SET revoked_at = now() WHERE client_id = ANY(@ids) AND revoked_at IS NULL");
        cmd.Parameters.AddWithValue("ids", _issued.ToArray());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public ValueTask DisposeAsync() => _source.DisposeAsync();
}
