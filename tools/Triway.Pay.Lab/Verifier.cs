using System.Data;
using Npgsql;

namespace Triway.Pay.Lab;

/// <summary>
/// Invariante nomeada. <see cref="Sql"/> devolve as linhas que VIOLAM a regra (esperado: nenhuma), primeira coluna em texto.
/// Parâmetros: @all (bool), @tenants (uuid[]), @arg (uuid, opcional). Somente SELECT.
/// </summary>
public sealed record Invariant(string Id, string Name, string Sql, bool Scoped = true, string? InfoSql = null);

public sealed record InvariantResult(Invariant Definition, IReadOnlyList<string> Violations, string? Info, string? Error)
{
    public bool Passed => Error is null && Violations.Count == 0;

    public string Evidence => Error is not null ? "erro: " + Error
        : Violations.Count > 0 ? $"{Violations.Count} violacao(oes): " + string.Join(", ", Violations.Take(5).Select(Truncate))
            + (Violations.Count > 5 ? ", ..." : "")
        : Info ?? "";

    private static string Truncate(string id) => id.Length > 12 ? id[..8] + "..." : id;
}

public interface IRowSource
{
    /// <summary>Executa um SELECT e devolve a primeira coluna de cada linha (no máximo 1000).</summary>
    Task<IReadOnlyList<string>> QueryAsync(string sql, Guid[]? tenants, Guid? arg, CancellationToken ct);
}

public sealed class InvariantVerifier(IRowSource rows)
{
    public static readonly IReadOnlyList<Invariant> All =
    [
        new("I1", "todo journal esta balanceado (debitos = creditos por moeda)", """
            SELECT j.id::text FROM journals j
            WHERE (@all OR j.tenant_id = ANY(@tenants)) AND (
                NOT EXISTS (SELECT 1 FROM ledger_entries e WHERE (e.tenant_id, e.journal_id) = (j.tenant_id, j.id))
                OR EXISTS (SELECT 1 FROM ledger_entries e WHERE (e.tenant_id, e.journal_id) = (j.tenant_id, j.id)
                    GROUP BY e.currency
                    HAVING coalesce(sum(e.amount_minor) FILTER (WHERE e.side = 'Debit'), 0)
                        <> coalesce(sum(e.amount_minor) FILTER (WHERE e.side = 'Credit'), 0)))
            """),
        new("I2", "nenhum source_event_id duplicado", """
            SELECT source_event_id::text FROM journals WHERE (@all OR tenant_id = ANY(@tenants))
            GROUP BY tenant_id, source_event_id HAVING count(*) > 1
            """),
        new("I3", "todo pagamento capturado tem exatamente 1 lancamento de captura com o valor capturado", """
            SELECT p.id::text FROM payments p
            WHERE (@all OR p.tenant_id = ANY(@tenants)) AND p.state IN ('Captured', 'PartiallyRefunded', 'Refunded')
              AND (SELECT count(*) FROM payment_transitions t
                   JOIN journals j ON (j.tenant_id, j.source_event_id) = (t.tenant_id, t.event_id)
                   WHERE (t.tenant_id, t.payment_id) = (p.tenant_id, p.id) AND t."to" = 'Captured'
                     AND j.reverses_journal_id IS NULL AND j.currency = p.currency
                     AND (SELECT coalesce(sum(e.amount_minor), 0) FROM ledger_entries e
                          WHERE (e.tenant_id, e.journal_id) = (j.tenant_id, j.id) AND e.side = 'Debit') = p.amount_minor) <> 1
            """),
        new("I4", "soma dos estornos (nao falhos) <= valor capturado, por pagamento", """
            SELECT p.id::text FROM payments p JOIN refunds r ON (r.tenant_id, r.payment_id) = (p.tenant_id, p.id)
            WHERE (@all OR p.tenant_id = ANY(@tenants)) AND r.state <> 'Failed'
            GROUP BY p.tenant_id, p.id, p.amount_minor HAVING sum(r.amount_minor) > p.amount_minor
            """),
        new("I5", "nenhum evento do outbox sumiu (criacao, captura e estorno confirmado tem evento; estados exclusivos)", """
            SELECT 'dual:' || o.event_id::text FROM outbox o
            WHERE (@all OR o.tenant_id = ANY(@tenants)) AND o.dispatched_at IS NOT NULL AND o.dead_at IS NOT NULL
            UNION ALL
            SELECT 'created:' || p.id::text FROM payments p
            WHERE (@all OR p.tenant_id = ANY(@tenants)) AND NOT EXISTS (
                SELECT 1 FROM outbox o WHERE (o.tenant_id, o.aggregate_id) = (p.tenant_id, p.id) AND o.type = 'PaymentCreated')
            UNION ALL
            SELECT 'captured:' || p.id::text FROM payments p
            WHERE (@all OR p.tenant_id = ANY(@tenants)) AND p.state IN ('Captured', 'PartiallyRefunded', 'Refunded') AND NOT EXISTS (
                SELECT 1 FROM outbox o WHERE (o.tenant_id, o.aggregate_id) = (p.tenant_id, p.id) AND o.type = 'PaymentCaptured')
            UNION ALL
            SELECT 'refund:' || r.id::text FROM refunds r
            WHERE (@all OR r.tenant_id = ANY(@tenants)) AND r.state = 'Confirmed' AND NOT EXISTS (
                SELECT 1 FROM outbox o WHERE (o.tenant_id, o.aggregate_id) = (r.tenant_id, r.id) AND o.type = 'RefundConfirmed')
            """, InfoSql: """
            SELECT 'outbox pendente=' || count(*) FILTER (WHERE dispatched_at IS NULL AND dead_at IS NULL)
                || ' entregue=' || count(*) FILTER (WHERE dispatched_at IS NOT NULL)
                || ' morto=' || count(*) FILTER (WHERE dead_at IS NOT NULL) FROM outbox
            WHERE (@all OR tenant_id = ANY(@tenants))
            """),
        new("I6", "nenhuma tentativa Captured sem transicao Captured do pagamento", """
            SELECT a.id::text FROM payment_attempts a
            WHERE (@all OR a.tenant_id = ANY(@tenants)) AND a.state = 'Captured' AND NOT EXISTS (
                SELECT 1 FROM payment_transitions t
                WHERE (t.tenant_id, t.payment_id) = (a.tenant_id, a.payment_id) AND t."to" = 'Captured')
            """),
        new("I7", "trilha de auditoria sem lacuna por tenant (global, a chave do tenant e um hash)", """
            SELECT s.log_id || '/' || left(s.tenant, 8) FROM audit_tenant_sequence s
            LEFT JOIN audit_log_events e ON (e.log_id, e.tenant) = (s.log_id, s.tenant)
            GROUP BY s.log_id, s.tenant, s.last_seq
            HAVING count(e.seq) <> s.last_seq OR min(e.seq) IS DISTINCT FROM 1 OR max(e.seq) <> s.last_seq
            """, Scoped: false),
    ];

    /// <summary>Roda todas as invariantes. <paramref name="tenants"/> nulo = banco inteiro.</summary>
    public async Task<IReadOnlyList<InvariantResult>> VerifyAsync(Guid[]? tenants, CancellationToken ct)
    {
        var results = new List<InvariantResult>();
        foreach (var invariant in All)
        {
            var scope = invariant.Scoped ? tenants : null;
            try
            {
                var violations = await rows.QueryAsync(invariant.Sql, scope, null, ct);
                string? info = null;
                if (invariant.InfoSql is not null)
                    info = (await rows.QueryAsync(invariant.InfoSql, scope, null, ct)).FirstOrDefault();
                results.Add(new(invariant, violations, info, null));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                results.Add(new(invariant, [], null, exception.GetType().Name));
            }
        }
        return results;
    }
}

/// <summary>Executa cada consulta numa transação READ ONLY: o PostgreSQL recusa qualquer escrita.</summary>
public sealed class NpgsqlRowSource(string connection) : IRowSource, IAsyncDisposable
{
    private readonly NpgsqlDataSource _source = NpgsqlDataSource.Create(connection);

    public async Task<IReadOnlyList<string>> QueryAsync(string sql, Guid[]? tenants, Guid? arg, CancellationToken ct)
    {
        await using var conn = await _source.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await using (var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", conn, tx))
            await readOnly.ExecuteNonQueryAsync(ct);
        await using var command = new NpgsqlCommand(sql, conn, tx);
        command.Parameters.AddWithValue("all", tenants is null);
        command.Parameters.Add(new NpgsqlParameter("tenants", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Uuid)
        { Value = tenants ?? [] });
        command.Parameters.Add(new NpgsqlParameter("arg", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)arg ?? DBNull.Value });
        var found = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (found.Count < 1000 && await reader.ReadAsync(ct))
            found.Add(reader.GetString(0));
        return found;
    }

    public ValueTask DisposeAsync() => _source.DisposeAsync();
}
