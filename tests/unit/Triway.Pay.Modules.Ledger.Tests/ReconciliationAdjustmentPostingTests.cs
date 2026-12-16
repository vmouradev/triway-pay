using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Ledger.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Ledger.Tests;

public sealed class ReconciliationAdjustmentPostingTests
{
    private static readonly TenantId Tenant = new(Guid.NewGuid());
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void StatementGreaterThanLedgerDebitsReceivableAndCreditsTheAdjustmentAccount()
    {
        var journal = ReconciliationAdjustmentPosting.CreateJournal(Tenant, Guid.NewGuid(), Guid.NewGuid(), 250, "BRL", Now);
        Assert.Collection(journal.Entries,
            debit => Assert.Equal(new LedgerEntry("PspReceivable", EntrySide.Debit, Money.Create(250, "BRL")), debit),
            credit => Assert.Equal(new LedgerEntry("ReconciliationAdjustment", EntrySide.Credit, Money.Create(250, "BRL")), credit));
    }

    [Fact]
    public void StatementLessThanLedgerInvertsTheSidesWithTheAbsoluteAmount()
    {
        var journal = ReconciliationAdjustmentPosting.CreateJournal(Tenant, Guid.NewGuid(), Guid.NewGuid(), -250, "BRL", Now);
        Assert.Collection(journal.Entries,
            debit => Assert.Equal(new LedgerEntry("ReconciliationAdjustment", EntrySide.Debit, Money.Create(250, "BRL")), debit),
            credit => Assert.Equal(new LedgerEntry("PspReceivable", EntrySide.Credit, Money.Create(250, "BRL")), credit));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(long.MinValue)]
    public void ZeroAndUnrepresentableAmountsAreRejected(long amount) =>
        Assert.ThrowsAny<ArgumentException>(() =>
            ReconciliationAdjustmentPosting.CreateJournal(Tenant, Guid.NewGuid(), Guid.NewGuid(), amount, "BRL", Now));

    [Fact]
    public void SourceEventIdIsDeterministicPerTenantAndCase()
    {
        var tenant = Guid.NewGuid();
        var caseId = Guid.NewGuid();
        var id = ReconciliationAdjustmentPosting.SourceEventId(tenant, caseId);
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal(id, ReconciliationAdjustmentPosting.SourceEventId(tenant, caseId));
        Assert.NotEqual(id, ReconciliationAdjustmentPosting.SourceEventId(Guid.NewGuid(), caseId));
        Assert.NotEqual(id, ReconciliationAdjustmentPosting.SourceEventId(tenant, Guid.NewGuid()));
    }

    [Fact]
    public void AccountIsPartOfTheChartAsRevenue() =>
        Assert.Contains(ChartOfAccounts.Accounts, a => a == new LedgerAccount("ReconciliationAdjustment", AccountType.Revenue));
}
