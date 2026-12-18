using System.Diagnostics.Metrics;

namespace Triway.Pay.Api;

internal static class ApiMetrics
{
    private static readonly Meter Meter = new("Triway.Pay");
    private static readonly Counter<long> Lookups = Meter.CreateCounter<long>("triway.cache.lookup");
    private static readonly Counter<long> Busy = Meter.CreateCounter<long>("triway.admission.rejected");
    private static readonly Counter<long> Transient = Meter.CreateCounter<long>("triway.payment.transient_rejected");

    internal static void CacheLookup(string cache, bool IsHit)
    {
        try
        {
            Lookups.Add(1, new("cache", cache), new("result", IsHit ? "hit" : "miss"));
        }
        catch (Exception) { }
    }

    internal static void AdmissionRejected() => Increment(Busy);

    internal static void TransientRejected() => Increment(Transient);

    private static void Increment(Counter<long> counter)
    {
        try
        {
            counter.Add(1);
        }
        catch (Exception) { }
    }
}
