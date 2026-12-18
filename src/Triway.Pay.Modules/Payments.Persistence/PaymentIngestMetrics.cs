using System.Diagnostics.Metrics;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Persistence;

internal static class PaymentIngestMetrics
{
    private static readonly Meter Meter = new("Triway.Pay");
    private static readonly Counter<long> Accepted = Meter.CreateCounter<long>("triway.payment.accepted");
    private static readonly Counter<long> Spills = Meter.CreateCounter<long>("triway.payment.spill");
    private static readonly Counter<long> Appends = Meter.CreateCounter<long>("triway.journal.append");

    internal static void DatabaseResult(CreatePaymentResult result)
    {
        if (result.Outcome == CreatePaymentOutcome.Succeeded)
            Record(Accepted, "mode", "db");
    }

    internal static void Spill() => Record(Spills);

    internal static void Append(bool IsSuccessful)
    {
        Record(Appends, "result", IsSuccessful ? "success" : "failure");
        if (IsSuccessful)
            Record(Accepted, "mode", "journal");
    }

    private static void Record(Counter<long> counter, string? key = null, string? value = null)
    {
        try
        {
            if (key is null)
                counter.Add(1);
            else
                counter.Add(1, new KeyValuePair<string, object?>(key, value));
        }
        catch (Exception) { }
    }
}
