using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Ledger.Application;
using Triway.Pay.Modules.Ledger.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class PostgresLedgerReadStore(DbContextOptions<PaymentsDbContext> options) : ILedgerReadStore
{
    private sealed record Row(Guid SourceEventId, string Currency, DateTimeOffset PostedAt, Guid? ReversesJournalId,
        string AccountId, string Side, long AmountMinor);

    public async Task<IReadOnlyList<JournalSummary>> ListAsync(TenantId tenant, JournalPosition? after, int take,
        CancellationToken ct)
    {
        await using var db = new PaymentsDbContext(options);
        var query = db.Database.SqlQuery<JournalSummary>($"""
            SELECT id AS "Id", source_event_id AS "SourceEventId", currency AS "Currency",
                   posted_at AS "PostedAt", reverses_journal_id AS "ReversesJournalId"
            FROM journals WHERE tenant_id = {tenant.Value}
            """);
        if (after is not null)
            query = query.Where(j => EF.Functions.LessThan(ValueTuple.Create(j.PostedAt, j.Id),
                ValueTuple.Create(after.PostedAt, after.Id)));

        return await query.OrderByDescending(j => j.PostedAt).ThenByDescending(j => j.Id).Take(take).ToListAsync(ct);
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
