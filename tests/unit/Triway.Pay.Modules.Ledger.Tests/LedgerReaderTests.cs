using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Ledger.Application;
using Triway.Pay.Modules.Ledger.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Ledger.Tests;

public sealed class LedgerReaderTests
{
    [Fact]
    public async Task CursorIsExclusiveCanonicalAndBoundToTenant()
    {
        var tenant = new TenantId(Guid.NewGuid());
        var store = new Store();
        var reader = new LedgerReader(store);
        var page = (await reader.ListAsync(tenant, null, null, default)).Page!;
        Assert.Equal(26, store.Take);
        Assert.Equal(25, page.Items.Count);
        var cursor = Assert.IsType<string>(page.NextCursor);
        var last = page.Items[^1];
        var end = await reader.ListAsync(tenant, cursor, 100, default);
        Assert.Equal(new JournalPosition(last.PostedAt, last.Id), store.After);
        Assert.Equal(101, store.Take);
        Assert.Null(end.Page!.NextCursor);
        var changed = (cursor[0] == 'A' ? "B" : "A") + cursor[1..];
        foreach (var invalid in new[] { "", "bad", changed, cursor + "=" })
            Assert.Equal(JournalListOutcome.InvalidRequest, (await reader.ListAsync(tenant, invalid, null, default)).Outcome);
        Assert.Equal(JournalListOutcome.InvalidRequest,
            (await reader.ListAsync(new(Guid.NewGuid()), cursor, null, default)).Outcome);
        foreach (var size in new[] { 0, -1, 101 })
            Assert.Equal(JournalListOutcome.InvalidRequest, (await reader.ListAsync(tenant, null, size, default)).Outcome);
        Assert.Equal(2, store.Calls);
    }

    [Fact]
    public void TotalsGroupEntriesBySideWithoutLosingMinorUnits()
    {
        var detail = new JournalDetail(new(Guid.NewGuid(), Guid.NewGuid(), "BRL", DateTimeOffset.UnixEpoch, null),
            [new("a", EntrySide.Debit, Money.Create(101, "BRL")),
             new("b", EntrySide.Credit, Money.Create(99, "BRL")),
             new("c", EntrySide.Credit, Money.Create(2, "BRL"))]);
        Assert.Equal(101, detail.DebitMinor);
        Assert.Equal(101, detail.CreditMinor);
    }

    private sealed class Store : ILedgerReadStore
    {
        public int Calls { get; private set; }
        public int Take { get; private set; }
        public JournalPosition? After { get; private set; }

        public Task<IReadOnlyList<JournalSummary>> ListAsync(TenantId tenant, JournalPosition? after, int take, CancellationToken ct)
        {
            Calls++;
            Take = take;
            After = after;
            return Task.FromResult<IReadOnlyList<JournalSummary>>(Enumerable.Range(1, 26).Select(i =>
                new JournalSummary(Guid.NewGuid(), Guid.NewGuid(), "BRL", DateTimeOffset.UnixEpoch.AddMinutes(-i), null)).ToArray());
        }

        public Task<JournalDetail?> FindAsync(TenantId tenant, Guid id, CancellationToken ct) => throw new NotSupportedException();
    }
}
