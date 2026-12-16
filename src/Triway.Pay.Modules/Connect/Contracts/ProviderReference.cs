namespace Triway.Pay.Modules.Connect.Contracts;

public readonly record struct ProviderReference
{
    public ProviderReference(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }
}
