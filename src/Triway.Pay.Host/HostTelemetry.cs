using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Triway.Pay.Host;

internal static class HostTelemetry
{
    public static void Configure(IServiceCollection services)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT")))
            return;

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("Triway.Pay"))
            .WithMetrics(metrics => metrics.AddMeter("Triway.Pay").AddOtlpExporter())
            .WithTracing(traces => traces.AddSource("Triway.Pay")
                .AddAspNetCoreInstrumentation()
                .AddProcessor(new HttpTracePrivacy())
                .AddOtlpExporter());
    }

    private sealed class HttpTracePrivacy : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity activity)
        {
            if (activity.Kind != ActivityKind.Server)
                return;

            activity.DisplayName = activity.GetTagItem("http.route") as string ?? "HTTP";
            activity.TraceStateString = null;
            foreach (var tag in activity.TagObjects.ToArray())
                if (tag.Key is not ("http.route" or "http.response.status_code"))
                    activity.SetTag(tag.Key, null);
        }
    }
}
