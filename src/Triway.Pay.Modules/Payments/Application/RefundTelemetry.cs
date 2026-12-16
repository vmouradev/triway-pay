using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Triway.Pay.Modules.Payments.Application;

internal static class RefundTelemetry
{
    private const string SourceName = "Triway.Pay";
    private static readonly Lazy<ActivitySource> Activities = new(() => new ActivitySource(SourceName));
    private static readonly Lazy<(Counter<long> Results, Counter<long> ItemFailed)> Counters = new(() =>
    {
        var meter = new Meter(SourceName);
        return (meter.CreateCounter<long>("triway.refund.dispatch.results"),
            meter.CreateCounter<long>("triway.refund.item_failed"));
    });

    internal static Activity? StartDispatch()
    {
        var previous = Activity.Current;
        try
        {
            return Activities.Value.StartActivity("refund.dispatch");
        }
        catch (Exception)
        {
            Activity.Current = previous;
            return null;
        }
    }

    internal static void StopDispatch(Activity? activity)
    {
        try
        {
            activity?.Dispose();
        }
        catch (Exception)
        {
            // Listener callbacks are best effort.
        }
    }

    internal static void RecordDispatchResults(IReadOnlyDictionary<RefundProcessResult, int> counts)
    {
        try
        {
            foreach (var (result, count) in counts)
                Counters.Value.Results.Add(count, new KeyValuePair<string, object?>("result", result.ToString()));
        }
        catch (Exception)
        {
            // Listener callbacks are best effort.
        }
    }

    internal static void RecordItemFailure()
    {
        try
        {
            Counters.Value.ItemFailed.Add(1);
        }
        catch (Exception)
        {
            // Listener callbacks are best effort.
        }
    }
}
