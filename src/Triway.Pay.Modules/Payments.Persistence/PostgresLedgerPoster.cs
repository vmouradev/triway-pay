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

        var accountIds = ChartOfAccounts.Accounts.Select(account => account.Id).ToArray();
        var accountTypes = ChartOfAccounts.Accounts.Select(account => account.Type.ToString()).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ledger_accounts (tenant_id, id, currency, account_type)
            SELECT {tenant}, a.id, {journal.Currency}, a.account_type
            FROM unnest({accountIds}::text[], {accountTypes}::text[]) AS a(id, account_type)
            ON CONFLICT DO NOTHING
            """, cancellationToken);

        var entryAccounts = journal.Entries.Select(entry => entry.AccountId).ToArray();
        var entryCurrencies = journal.Entries.Select(entry => entry.Amount.Currency).ToArray();
        var entrySides = journal.Entries.Select(entry => entry.Side.ToString()).ToArray();
        var entryAmounts = journal.Entries.Select(entry => entry.Amount.AmountMinor).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ledger_entries (tenant_id, journal_id, account_id, currency, side, amount_minor)
            SELECT {tenant}, {journal.Id}, e.account_id, e.currency, e.side, e.amount_minor
            FROM unnest({entryAccounts}::text[], {entryCurrencies}::text[], {entrySides}::text[], {entryAmounts}::bigint[])
                AS e(account_id, currency, side, amount_minor)
            """, cancellationToken);

        await OutboxWriter.InsertAsync(db, new IntegrationEvent(Guid.NewGuid(), "JournalPosted", 1, tenant,
            journal.Id, 1, journal.PostedAtUtc, null, journal.SourceEventId.ToString("D"), "{}"), cancellationToken);
        return true;
    }
}
