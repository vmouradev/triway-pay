using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Ledger.Application;

public sealed class LedgerReader(ILedgerReadStore store) : ILedgerReader
{
    private readonly JournalCursor _cursor = new();

    public async Task<JournalListResult> ListAsync(TenantId tenant, string? cursor, int? limit, CancellationToken ct)
    {
        var size = limit ?? 25;
        if (size is < 1 or > 100)
            return JournalListResult.InvalidRequest;

        var after = cursor is null ? null : _cursor.Decode(tenant, cursor);
        if (cursor is not null && after is null)
            return JournalListResult.InvalidRequest;

        var rows = await store.ListAsync(tenant, after, size + 1, ct);
        var next = rows.Count > size ? _cursor.Encode(tenant, rows[size - 1]) : null;
        return new(new JournalPage(rows.Take(size).ToArray(), next));
    }

    public Task<JournalDetail?> FindAsync(TenantId tenant, Guid id, CancellationToken ct) =>
        store.FindAsync(tenant, id, ct);
}
