namespace Triway.Pay.SharedKernel;

/// <summary>Receives operational events with stable names and sanitized fields.</summary>
public interface IOperationalLog
{
    void Error(string eventName, IReadOnlyDictionary<string, string> fields);
}

public sealed class NullOperationalLog : IOperationalLog
{
    public static NullOperationalLog Instance { get; } = new();

    private NullOperationalLog() { }

    public void Error(string eventName, IReadOnlyDictionary<string, string> fields) { }
}
