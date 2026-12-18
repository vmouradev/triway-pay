using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Ledger.Application;
using Triway.Pay.Modules.Ledger.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class PostgresLedgerReadStore(DbContextOptions<PaymentsDbContext> options) : ILedgerReadStore
{
    private readonly PooledReads reads = new(options);

    private sealed record Row(Guid SourceEventId, string Currency, DateTimeOffset PostedAt, Guid? ReversesJournalId,
        string AccountId, string Side, long AmountMinor);

    public async Task<IReadOnlyList<JournalSummary>> ListAsync(TenantId tenant, JournalPosition? after, int take,
        CancellationToken ct)
    {
        await using var lease = await reads.LeaseAsync(ct);
        await using var command = new NpgsqlCommand { Connection = lease.Connection };
        var sql = new StringBuilder("""
            SELECT id, source_event_id, currency, posted_at, reverses_journal_id
            FROM journals WHERE tenant_id = $1
            """);
        command.Parameters.Add(new() { Value = tenant.Value });
        if (after is not null)
        {
            command.Parameters.Add(new() { Value = after.PostedAt });
            command.Parameters.Add(new() { Value = after.Id });
            sql.Append(" AND (posted_at, id) < ($2, $3)");
        }
        command.Parameters.Add(new() { Value = take });
        command.CommandText = sql.Append(" ORDER BY posted_at DESC, id DESC LIMIT $")
            .Append(command.Parameters.Count).ToString();

        await using var reader = await command.ExecuteReaderAsync(ct);
        var items = new List<JournalSummary>(take);
        while (await reader.ReadAsync(ct))
            items.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2),
                reader.GetFieldValue<DateTimeOffset>(3), reader.IsDBNull(4) ? null : reader.GetGuid(4)));
        return items;
    }

    public async Task<JournalDetail?> FindAsync(TenantId tenant, Guid id, CancellationToken ct)
    {
        await using var db = new PaymentsDbContext(options);
        var rows = await db.Database.SqlQuery<Row>($"""
            SELECT j.source_event_id AS "SourceEventId", j.currency AS "Currency", j.posted_at AS "PostedAt",
                   j.reverses_journal_id AS "ReversesJournalId", a.id AS "AccountId", e.side AS "Side",
                   e.amount_minor AS "AmountMinor"
            FROM journals j
            JOIN ledger_entries e ON (e.tenant_id, e.journal_id, e.currency) = (j.tenant_id, j.id, j.currency)
            JOIN ledger_accounts a ON (a.tenant_id, a.id, a.currency) = (e.tenant_id, e.account_id, e.currency)
            WHERE j.tenant_id = {tenant.Value} AND j.id = {id}
            ORDER BY e.side DESC, a.id
            """).ToListAsync(ct);
        if (rows.Count == 0)
            return null;

        var row = rows[0];
        return new(new(id, row.SourceEventId, row.Currency, row.PostedAt, row.ReversesJournalId),
            rows.Select(e => new LedgerEntry(e.AccountId, Enum.Parse<EntrySide>(e.Side),
                Money.Create(e.AmountMinor, e.Currency))).ToArray());
    }
}
