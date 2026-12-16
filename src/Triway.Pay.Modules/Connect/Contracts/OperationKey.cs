namespace Triway.Pay.Modules.Connect.Contracts;

public readonly record struct OperationKey
{
    public OperationKey(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }
}
