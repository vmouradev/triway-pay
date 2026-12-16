namespace Triway.Pay.Modules.Risk;

public readonly record struct WindowCounts(int Payments, int Failures, int Refunds, long FixedCount);

public interface IRiskWindowStore
{
    /// <summary>Atomically include the event and return counts for its tenant and subject alone.</summary>
    WindowCounts Record(SecurityEvent current, TimeSpan window);
}
