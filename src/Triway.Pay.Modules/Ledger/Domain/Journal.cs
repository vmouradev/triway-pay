using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Ledger.Domain;

public sealed class Journal
{
    private Journal(TenantId tenantId, Guid id, Guid sourceEventId, string currency, DateTimeOffset postedAtUtc,
        IEnumerable<LedgerEntry> entries, Guid? reversesJournalId)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId.Value, Guid.Empty, nameof(tenantId));
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(sourceEventId, Guid.Empty);
        if (postedAtUtc == default || postedAtUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("The journal timestamp must be initialized in UTC.", nameof(postedAtUtc));

        ArgumentNullException.ThrowIfNull(entries);
        var snapshot = entries.ToArray();
        if (snapshot.Length < 2)
            throw new ArgumentException("At least two entries are required.", nameof(entries));

        var debits = Money.Create(0, currency);
        var credits = debits;
        var accountSides = new HashSet<(string AccountId, EntrySide Side)>();
        foreach (var entry in snapshot)
        {
            if (entry is null || entry.Amount.Currency != currency)
                throw new ArgumentException("Every entry must have the journal currency.", nameof(entries));
            if (!accountSides.Add((entry.AccountId, entry.Side)))
                throw new ArgumentException("An account can occur only once per side.", nameof(entries));

            if (entry.Side == EntrySide.Debit)
                debits = debits.Add(entry.Amount);
            else
                credits = credits.Add(entry.Amount);
        }

        if (debits != credits || accountSides.Select(entry => entry.AccountId).Distinct().Count() < 2)
            throw new ArgumentException("A journal must balance across at least two accounts.", nameof(entries));

        TenantId = tenantId;
        Id = id;
        SourceEventId = sourceEventId;
        Currency = currency;
        PostedAtUtc = postedAtUtc;
        ReversesJournalId = reversesJournalId;
        Entries = Array.AsReadOnly(snapshot);
    }

    public TenantId TenantId { get; }
    public Guid Id { get; }
    public Guid SourceEventId { get; }
    public string Currency { get; }
    public DateTimeOffset PostedAtUtc { get; }
    public Guid? ReversesJournalId { get; }
    public IReadOnlyList<LedgerEntry> Entries { get; }

    public static Journal Create(TenantId tenantId, Guid id, Guid sourceEventId, string currency,
        DateTimeOffset postedAtUtc, IEnumerable<LedgerEntry> entries) =>
        new(tenantId, id, sourceEventId, currency, postedAtUtc, entries, null);

    public Journal Reverse(Guid id, Guid sourceEventId, DateTimeOffset postedAtUtc)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Id);
        ArgumentOutOfRangeException.ThrowIfEqual(sourceEventId, SourceEventId);
        return new(TenantId, id, sourceEventId, Currency, postedAtUtc, Entries.Select(entry =>
            new LedgerEntry(entry.AccountId, entry.Side == EntrySide.Debit ? EntrySide.Credit : EntrySide.Debit,
                entry.Amount)), Id);
    }
}
