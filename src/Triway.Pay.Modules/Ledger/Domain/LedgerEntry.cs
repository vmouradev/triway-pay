using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Ledger.Domain;

public enum EntrySide
{
    Debit,
    Credit
}

public sealed record LedgerEntry
{
    public LedgerEntry(string accountId, EntrySide side, Money amount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount.AmountMinor, nameof(amount));
        if (!Enum.IsDefined(side))
            throw new ArgumentOutOfRangeException(nameof(side));

        AccountId = accountId;
        Side = side;
        Amount = amount;
    }

    public string AccountId { get; }
    public EntrySide Side { get; }
    public Money Amount { get; }
}
