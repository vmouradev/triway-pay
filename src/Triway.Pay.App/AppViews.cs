using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.App;

public abstract class AppViews(ILogger logger)
{
    public bool Unavailable { get; private set; }

    protected async Task<T?> ReadAsync<T>(HttpContext http, Func<TenantId, CancellationToken, Task<T?>> read)
        where T : class
    {
        var tenant = new TenantId(Guid.Parse(http.User.FindFirst("tenant_id")!.Value));
        try
        {
            var result = await read(tenant, http.RequestAborted);
            if (result is null)
                SetRenderedStatus(http.Response, StatusCodes.Status404NotFound);
            return result;
        }
        catch (Exception) when (!http.RequestAborted.IsCancellationRequested)
        {
            logger.LogError("App query failed. Trace {TraceId}", http.TraceIdentifier);
            Unavailable = true;
            SetRenderedStatus(http.Response, StatusCodes.Status503ServiceUnavailable);
            return null;
        }
    }

    // Let SSR write the HTML before the API status-code middleware can substitute ProblemDetails.
    private static void SetRenderedStatus(HttpResponse response, int status) =>
        response.OnStarting(() =>
        {
            response.StatusCode = status;
            return Task.CompletedTask;
        });

    public static string Date(DateTimeOffset value) =>
        value.UtcDateTime.ToString("dd/MM/yyyy HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
