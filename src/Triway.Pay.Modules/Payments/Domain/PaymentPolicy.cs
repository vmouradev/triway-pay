using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Domain;

public sealed record PaymentPolicy
{
    public Money MaxAmount { get; }

    public PaymentPolicy(Money maxAmount)
    {
        if (maxAmount.Currency is null)
            throw new ArgumentException("Limite sem moeda.", nameof(maxAmount));
        ArgumentOutOfRangeException.ThrowIfZero(maxAmount.AmountMinor);
        MaxAmount = maxAmount;
    }

    public bool IsAboveLimit(Money amount) => amount > MaxAmount;
}
