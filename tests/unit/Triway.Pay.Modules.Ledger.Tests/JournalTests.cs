using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Ledger.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Ledger.Tests;

public sealed class JournalTests
{
    private static readonly TenantId Tenant = new(Guid.NewGuid());
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CaptureUsesReceivableAndSalesClearingWithTheOriginalAmount()
    {
        var id = Guid.NewGuid();
        var source = Guid.NewGuid();
        var captured = Money.Create(long.MaxValue, "BRL");
        var journal = CapturePosting.CreateJournal(Tenant, id, source, captured, Now);

        Assert.Equal((Tenant, id, source, "BRL", Now),
            (journal.TenantId, journal.Id, journal.SourceEventId, journal.Currency, journal.PostedAtUtc));
        Assert.Collection(journal.Entries,
            debit => Assert.Equal(new LedgerEntry("PspReceivable", EntrySide.Debit, captured), debit),
            credit => Assert.Equal(new LedgerEntry("SalesClearing", EntrySide.Credit, captured), credit));
    }

    [Fact]
    public void RefundInvertsTheCaptureSidesForTheRefundedAmountOnly()
    {
        var refunded = Money.Create(40, "BRL");
        var journal = RefundPosting.CreateJournal(Tenant, Guid.NewGuid(), Guid.NewGuid(), refunded, Now);

        Assert.Null(journal.ReversesJournalId);
        Assert.Collection(journal.Entries,
            debit => Assert.Equal(new LedgerEntry("SalesClearing", EntrySide.Debit, refunded), debit),
            credit => Assert.Equal(new LedgerEntry("PspReceivable", EntrySide.Credit, refunded), credit));
    }

    [Fact]
    public void RejectsEmptyUnbalancedAndRepeatedAccountsOnTheSameSide()
    {
        Assert.Throws<ArgumentException>(() => Post());
        Assert.Throws<ArgumentException>(() => Post(Entry("asset", EntrySide.Debit, 10)));
        Assert.Throws<ArgumentException>(() => Post(Entry("asset", EntrySide.Debit, 10),
            Entry("revenue", EntrySide.Credit, 9)));
        Assert.Throws<ArgumentException>(() => Post(Entry("asset", EntrySide.Debit, 5),
            Entry("asset", EntrySide.Debit, 5), Entry("revenue", EntrySide.Credit, 10)));
        Assert.Throws<ArgumentException>(() => Post(Entry("asset", EntrySide.Debit, 10),
            Entry("asset", EntrySide.Credit, 10)));
    }

    [Fact]
    public void RejectsNonpositiveAmountsAndOverflow()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Entry("asset", EntrySide.Debit, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LedgerEntry("asset", EntrySide.Debit, default));
        Assert.Throws<OverflowException>(() => Post(Entry("asset", EntrySide.Debit, long.MaxValue),
            Entry("expense", EntrySide.Debit, 1), Entry("revenue", EntrySide.Credit, long.MaxValue)));
    }

    [Fact]
    public void ReversalReferencesOriginalAndPreservesItsEntries()
    {
        var debit = Entry("asset", EntrySide.Debit, 10);
        var credit = Entry("revenue", EntrySide.Credit, 10);
        LedgerEntry[] entries = [debit, credit];
        var original = Post(entries);
        entries[0] = credit;
        var source = Guid.NewGuid();
        var reversed = original.Reverse(Guid.NewGuid(), source, Now.AddMinutes(1));

        Assert.Equal(original.Id, reversed.ReversesJournalId);
        Assert.Equal(source, reversed.SourceEventId);
        Assert.Equal(original.TenantId, reversed.TenantId);
        Assert.Equal(new[] { debit, credit }, original.Entries);
        Assert.Equal(new[] { Entry("asset", EntrySide.Credit, 10), Entry("revenue", EntrySide.Debit, 10) },
            reversed.Entries);
    }

    private static Journal Post(params LedgerEntry[] entries) =>
        Journal.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "BRL", Now, entries);

    private static LedgerEntry Entry(string account, EntrySide side, long amount) =>
        new(account, side, Money.Create(amount, "BRL"));
}
