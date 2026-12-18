using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace Triway.Pay.EndToEnd.Tests;

internal sealed class MeasurementLog : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly ConcurrentQueue<(string Name, double Value, string Tags)> _samples = new();

    public MeasurementLog()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == "Triway.Pay")
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<long>((i, value, tags, _) => Add(i, value, tags));
        _listener.SetMeasurementEventCallback<double>((i, value, tags, _) => Add(i, value, tags));
        _listener.Start();
    }

    private void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
        _samples.Enqueue((instrument.Name, value, string.Join(",", tags.ToArray().Select(t => $"{t.Key}={t.Value}"))));

    public double Total(string name, string tags = "") =>
        _samples.Where(s => s.Name == name && s.Tags == tags).Sum(s => s.Value);

    public double[] Values(string name) => _samples.Where(s => s.Name == name && s.Tags == "").Select(s => s.Value).ToArray();

    public void Dispose() => _listener.Dispose();
}
