using System.Diagnostics;
using System.Diagnostics.Metrics;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Host;

internal static class DrainMetrics
{
    private static readonly Meter Meter = new("Triway.Pay");
    private static readonly ActivitySource Source = new("Triway.Pay");
    private static readonly Counter<long> Drained = Meter.CreateCounter<long>("triway.journal.drained");
    private static readonly Counter<long> Outcomes = Meter.CreateCounter<long>("triway.journal.completed");
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("triway.journal.drain.duration", "s");
    private static readonly Histogram<double> Lag = Meter.CreateHistogram<double>("triway.journal.lag", "s");

    internal static Activity? Start(IReadOnlyList<IPaymentIngestEntry> entries, TimeProvider clock)
    {
        try
        {
            Drained.Add(entries.Count);
            if (Lag.Enabled)
            {
                var now = clock.GetUtcNow();
                foreach (var entry in entries)
                    Lag.Record(Math.Max(0, (now - entry.Record.AcceptedAtUtc).TotalSeconds));
            }
            return Source.StartActivity("journal.drain", ActivityKind.Consumer);
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static void Complete(string result)
    {
        try
        {
            Outcomes.Add(1, new KeyValuePair<string, object?>("result", result));
        }
        catch (Exception) { }
    }

    internal static void Finish(Activity? activity, long start)
    {
        try
        {
            activity?.Dispose();
            Duration.Record(Stopwatch.GetElapsedTime(start).TotalSeconds);
        }
        catch (Exception) { }
    }
}
