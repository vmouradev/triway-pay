using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Ledger.Application;
using Triway.Pay.Modules.Ledger.Domain;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Modules.Payments.Persistence;

internal sealed class PostgresLedgerPoster(PaymentsDbContext db) : ILedgerPoster
{
    public async Task<bool> TryPostAsync(Journal journal, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Ledger posting requires an active local transaction.");

        var tenant = journal.TenantId.Value;
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO journals (tenant_id, id, source_event_id, currency, posted_at, reverses_journal_id)
            VALUES ({tenant}, {journal.Id}, {journal.SourceEventId}, {journal.Currency}, {journal.PostedAtUtc},
                    {journal.ReversesJournalId})
            ON CONFLICT (tenant_id, source_event_id) DO NOTHING
            """, cancellationToken);
        if (inserted == 0)
            return false;

        foreach (var account in ChartOfAccounts.Accounts)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO ledger_accounts (tenant_id, id, currency, account_type)
                VALUES ({tenant}, {account.Id}, {journal.Currency}, {account.Type.ToString()})
                ON CONFLICT DO NOTHING
                """, cancellationToken);
        }

        foreach (var entry in journal.Entries)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO ledger_entries (tenant_id, journal_id, account_id, currency, side, amount_minor)
                VALUES ({tenant}, {journal.Id}, {entry.AccountId}, {entry.Amount.Currency}, {entry.Side.ToString()},
                        {entry.Amount.AmountMinor})
                """, cancellationToken);
        }

        await OutboxWriter.InsertAsync(db, new IntegrationEvent(Guid.NewGuid(), "JournalPosted", 1, tenant,
            journal.Id, 1, journal.PostedAtUtc, null, journal.SourceEventId.ToString("D"), "{}"), cancellationToken);
        return true;
    }
}
