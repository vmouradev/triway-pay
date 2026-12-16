using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Ledger.Domain;

namespace Triway.Pay.Modules.Ledger.Application;

public interface ILedgerReader
{
    Task<JournalListResult> ListAsync(TenantId tenant, string? cursor, int? limit, CancellationToken ct);
    Task<JournalDetail?> FindAsync(TenantId tenant, Guid id, CancellationToken ct);
}

public interface ILedgerReadStore
{
    Task<IReadOnlyList<JournalSummary>> ListAsync(TenantId tenant, JournalPosition? after, int take, CancellationToken ct);
    Task<JournalDetail?> FindAsync(TenantId tenant, Guid id, CancellationToken ct);
}

public sealed record JournalPosition(DateTimeOffset PostedAt, Guid Id);
public sealed record JournalSummary(Guid Id, Guid SourceEventId, string Currency, DateTimeOffset PostedAt, Guid? ReversesJournalId);
public sealed record JournalDetail(JournalSummary Journal, IReadOnlyList<LedgerEntry> Entries)
{
    public long DebitMinor => Entries.Where(e => e.Side == EntrySide.Debit).Sum(e => e.Amount.AmountMinor);
    public long CreditMinor => Entries.Where(e => e.Side == EntrySide.Credit).Sum(e => e.Amount.AmountMinor);
}

public sealed record JournalPage(IReadOnlyList<JournalSummary> Items, string? NextCursor);
public enum JournalListOutcome { Listed, InvalidRequest }

public sealed record JournalListResult(JournalPage? Page)
{
    public JournalListOutcome Outcome => Page is null ? JournalListOutcome.InvalidRequest : JournalListOutcome.Listed;
    public static JournalListResult InvalidRequest { get; } = new((JournalPage?)null);
}
