using System.Globalization;

namespace Triway.Pay.Modules.Reconciliation.Application;

public sealed class AdjustmentConfigurationException() : InvalidOperationException(
    "Defina Reconciliation:Adjustment:MaxMinor como inteiro entre 1 e 10000000.");

/// <summary>Limite de ajuste por decisao, em unidades minimas (valor absoluto). Acima dele a decisao e recusada.</summary>
public sealed class AdjustmentLimit
{
    public const long Default = 10_000;
    public const long Ceiling = 10_000_000;

    private AdjustmentLimit(long maxMinor) => MaxMinor = maxMinor;

    public long MaxMinor { get; }

    public static AdjustmentLimit Parse(string? value)
    {
        if (value is null)
            return new(Default);
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var max) || max is < 1 or > Ceiling)
            throw new AdjustmentConfigurationException();
        return new(max);
    }

    public bool Allows(long amountMinor) => amountMinor != long.MinValue && Math.Abs(amountMinor) <= MaxMinor;
}
