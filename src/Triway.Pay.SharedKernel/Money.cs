namespace Triway.Pay.SharedKernel;

/// <summary>Valor monetário não negativo em unidades mínimas (centavos), com moeda explícita. Nunca usa float/double.</summary>
public readonly record struct Money : IComparable<Money>
{
    // shortcut: só BRL suportado (docs/architecture/02-domain.md); ampliar via ADR ao adicionar moedas.
    private static readonly string[] Supported = ["BRL"];

    public long AmountMinor { get; }
    public string Currency { get; }

    private Money(long amountMinor, string currency)
    {
        AmountMinor = amountMinor;
        Currency = currency;
    }

    public static Money Create(long amountMinor, string currency)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amountMinor);
        ArgumentException.ThrowIfNullOrEmpty(currency);
        if (currency.Length != 3 || !currency.All(c => c is >= 'A' and <= 'Z'))
            throw new ArgumentException("Moeda deve ser um código ISO 4217 de 3 letras maiúsculas.", nameof(currency));
        if (Array.IndexOf(Supported, currency) < 0)
            throw new ArgumentException($"Moeda não suportada: {currency}.", nameof(currency));
        return new Money(amountMinor, currency);
    }

    public Money Add(Money other)
    {
        EnsureSameCurrency(other);
        return new Money(checked(AmountMinor + other.AmountMinor), Currency);
    }

    public Money Subtract(Money other)
    {
        EnsureSameCurrency(other);
        if (other.AmountMinor > AmountMinor)
            throw new InvalidOperationException("Subtração resultaria em valor negativo.");
        return new Money(AmountMinor - other.AmountMinor, Currency);
    }

    public int CompareTo(Money other)
    {
        EnsureSameCurrency(other);
        return AmountMinor.CompareTo(other.AmountMinor);
    }

    public static bool operator <(Money a, Money b) => a.CompareTo(b) < 0;
    public static bool operator >(Money a, Money b) => a.CompareTo(b) > 0;
    public static bool operator <=(Money a, Money b) => a.CompareTo(b) <= 0;
    public static bool operator >=(Money a, Money b) => a.CompareTo(b) >= 0;

    private void EnsureSameCurrency(Money other)
    {
        // default(Money) tem Currency nula: nunca combinável (falha fechada).
        if (Currency is null || other.Currency is null || Currency != other.Currency)
            throw new InvalidOperationException($"Moedas diferentes ou ausentes: {Currency} e {other.Currency}.");
    }
}
