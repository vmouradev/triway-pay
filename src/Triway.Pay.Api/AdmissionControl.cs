using System.Globalization;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Triway.Pay.Api;

public static class AdmissionControl
{
    public const string Key = "Admission:MaxInFlight";

    public static void Use(WebApplication app)
    {
        var max = ReadLimit(app.Configuration, Key) ?? 0;
        var maxQueue = ReadLimit(app.Configuration, "Admission:MaxQueue") ?? Math.Max(2, max);
        var timeout = ReadLimit(app.Configuration, "Admission:QueueTimeoutMs") ?? 1000;
        if (max == 0)
            return;

        var slots = new SemaphoreSlim(max, max);
        var waiting = new Dictionary<int, int>();
        var queued = 0;
        var perClient = (maxQueue + 1) / 2;

        async Task<bool> EnterAsync(HttpContext context)
        {
            if (slots.Wait(0, context.RequestAborted))
                return true;

            var key = QueueKey(context);
            lock (waiting)
            {
                var count = waiting.GetValueOrDefault(key);
                if (queued >= maxQueue || count >= perClient)
                    return false;
                waiting[key] = count + 1;
                queued++;
            }

            try
            {
                return await slots.WaitAsync(timeout, context.RequestAborted);
            }
            finally
            {
                lock (waiting)
                {
                    if (--waiting[key] == 0)
                        waiting.Remove(key);
                    queued--;
                }
            }
        }

        app.Use(async (context, next) =>
        {
            if (!HttpMethods.IsGet(context.Request.Method) || context.Request.Path.StartsWithSegments("/health"))
            {
                await next(context);
                return;
            }

            if (!await EnterAsync(context))
            {
                ApiMetrics.AdmissionRejected();
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.Headers.RetryAfter = "1";
                return;
            }

            try
            {
                context.RequestAborted.ThrowIfCancellationRequested();
                await next(context);
            }
            finally
            {
                slots.Release();
            }
        });
    }

    private static int? ReadLimit(IConfiguration configuration, string key)
    {
        if (configuration[key] is not { } value)
            return null;
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) || limit is < 1 or > 100000)
            throw new RateLimitConfigurationException(key);
        return limit;
    }

    private static int QueueKey(HttpContext context)
    {
        var values = context.Request.Headers.Authorization;
        if (values.Count == 1 && AuthenticationHeaderValue.TryParse(values[0], out var header) &&
            header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) && header.Parameter is { Length: > 0 } token)
            return token.GetHashCode(StringComparison.Ordinal);

        return GeneralRateLimitPolicy.IpKey(context.Connection.RemoteIpAddress).GetHashCode(StringComparison.Ordinal);
    }
}
