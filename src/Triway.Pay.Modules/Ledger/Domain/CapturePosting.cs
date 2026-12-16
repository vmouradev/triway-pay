using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Ledger.Domain;

public enum AccountType
{
    Asset,
    Revenue,
    Expense
}

public sealed record LedgerAccount(string Id, AccountType Type);

public static class ChartOfAccounts
{
    // O plano de contas candidato precisa de validação do contador antes do uso comercial.
    public static LedgerAccount PspReceivable { get; } = new(nameof(PspReceivable), AccountType.Asset);
    public static LedgerAccount SalesClearing { get; } = new(nameof(SalesClearing), AccountType.Revenue);
    public static LedgerAccount FeeExpense { get; } = new(nameof(FeeExpense), AccountType.Expense);
    public static LedgerAccount MerchantBank { get; } = new(nameof(MerchantBank), AccountType.Asset);
    // Contrapartida dos ajustes aprovados na conciliacao (spec 007, ADR-029). Credito = extrato maior que o razao.
    public static LedgerAccount ReconciliationAdjustment { get; } =
        new(nameof(ReconciliationAdjustment), AccountType.Revenue);

    public static IReadOnlyList<LedgerAccount> Accounts { get; } =
        Array.AsReadOnly(new[] { PspReceivable, SalesClearing, FeeExpense, MerchantBank, ReconciliationAdjustment });
}

public static class CapturePosting
{
    public static Journal CreateJournal(TenantId tenantId, Guid id, Guid sourceEventId, Money captured,
        DateTimeOffset postedAtUtc) =>
        Journal.Create(tenantId, id, sourceEventId, captured.Currency, postedAtUtc,
        [
            new(ChartOfAccounts.PspReceivable.Id, EntrySide.Debit, captured),
            new(ChartOfAccounts.SalesClearing.Id, EntrySide.Credit, captured)
        ]);
}

public static class RefundPosting
{
    // Compensating journal: the inverse sides of the capture, for the refunded amount only.
    // It does not set ReversesJournalId because a payment may have several partial refunds.
    public static Journal CreateJournal(TenantId tenantId, Guid id, Guid sourceEventId, Money refunded,
        DateTimeOffset postedAtUtc) =>
        Journal.Create(tenantId, id, sourceEventId, refunded.Currency, postedAtUtc,
        [
            new(ChartOfAccounts.SalesClearing.Id, EntrySide.Debit, refunded),
            new(ChartOfAccounts.PspReceivable.Id, EntrySide.Credit, refunded)
        ]);
}

public static class ReconciliationAdjustmentPosting
{
    /// <summary>Id do journal derivado do tenant e do caso: um caso so pode gerar um lancamento.</summary>
    public static Guid SourceEventId(Guid tenantId, Guid caseId)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"reconciliation-adjustment:{tenantId:N}:{caseId:N}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    /// <summary>
    /// Ajuste assinado = extrato menos razao. Positivo (extrato maior): debito em PspReceivable e credito em
    /// ReconciliationAdjustment. Negativo (extrato menor): o inverso, pelo valor absoluto.
    /// </summary>
    public static Journal CreateJournal(TenantId tenantId, Guid id, Guid sourceEventId, long signedAmountMinor,
        string currency, DateTimeOffset postedAtUtc)
    {
        ArgumentOutOfRangeException.ThrowIfZero(signedAmountMinor);
        ArgumentOutOfRangeException.ThrowIfEqual(signedAmountMinor, long.MinValue);
        var amount = Money.Create(Math.Abs(signedAmountMinor), currency);
        var (debit, credit) = signedAmountMinor > 0
            ? (ChartOfAccounts.PspReceivable, ChartOfAccounts.ReconciliationAdjustment)
            : (ChartOfAccounts.ReconciliationAdjustment, ChartOfAccounts.PspReceivable);
        return Journal.Create(tenantId, id, sourceEventId, currency, postedAtUtc,
        [
            new(debit.Id, EntrySide.Debit, amount),
            new(credit.Id, EntrySide.Credit, amount)
        ]);
    }
}
