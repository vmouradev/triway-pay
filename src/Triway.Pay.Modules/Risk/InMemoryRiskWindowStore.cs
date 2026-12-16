namespace Triway.Pay.Modules.Risk;

public sealed class InMemoryRiskWindowStore : IRiskWindowStore
{
    private sealed class History
    {
        public readonly Queue<(long Time, EventKind Kind)> Recent = new();
        public long Last;
        public long FixedCount;
    }

    private readonly Dictionary<RiskIdentity, History> histories = [];
    private readonly int maxSubjects;
    private readonly int maxEvents;
    private TimeSpan? duration;
    private long earliestNewHistory;

    public InMemoryRiskWindowStore(int maxSubjects = 1024, int maxEvents = 256)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSubjects);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEvents);
        this.maxSubjects = maxSubjects;
        this.maxEvents = maxEvents;
    }

    public WindowCounts Record(SecurityEvent current, TimeSpan window)
    {
        lock (histories)
        {
            if (window <= TimeSpan.Zero || duration.HasValue && duration != window)
                throw new ArgumentException("Use one window duration per store.", nameof(window));
            duration = window;
            var now = current.OccurredAt.UtcTicks;
            var cutoff = now - window.Ticks;
            if (!histories.TryGetValue(current.Identity, out var history))
            {
                // An unknown key may have been evicted. Never recreate it inside a discarded window.
                if (now < earliestNewHistory)
                    throw new ArgumentException("Event predates retained history.", nameof(current));
                if (histories.Count == maxSubjects)
                {
                    var oldestHistory = histories.MinBy(x => x.Value.Last);
                    if (oldestHistory.Value.Last > cutoff)
                        throw new InvalidOperationException("No expired subject available.");
                    earliestNewHistory = Math.Max(earliestNewHistory, oldestHistory.Value.Last + window.Ticks);
                    histories.Remove(oldestHistory.Key);
                }
                histories.Add(current.Identity, history = new());
            }
            if (now < history.Last)
                throw new ArgumentException("Out-of-order event.", nameof(current));

            if (now / window.Ticks != history.Last / window.Ticks)
                history.FixedCount = 0;
            history.FixedCount = checked(history.FixedCount + 1);
            history.Last = now;
            var events = history.Recent;
            while (events.TryPeek(out var oldest) && (oldest.Time <= cutoff || events.Count >= maxEvents))
                events.Dequeue();
            events.Enqueue((now, current.Kind));
            return new(events.Count(x => x.Kind == EventKind.PaymentAttempt),
                events.Count(x => x.Kind == EventKind.AuthFailure),
                events.Count(x => x.Kind == EventKind.RefundRequest), history.FixedCount);
        }
    }
}
