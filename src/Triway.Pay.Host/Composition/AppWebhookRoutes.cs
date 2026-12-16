using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Triway.Pay.App;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Webhooks.Application;

namespace Triway.Pay.Host;

internal static class AppWebhookRoutes
{
    public static void Map(WebApplication app) =>
        app.MapPost("/app/webhooks/{id:guid}/enable", EnableAsync)
            .RequireAuthorization(AppNavigation.User)
            .RequireAuthorization(policy => policy.RequireClaim("scope", Scopes.WebhooksWrite));

    private static async Task<IResult> EnableAsync(Guid id, HttpContext http, IAntiforgery csrf,
        IWebhookAdministration admin, ILogger<WebhookViews> logger)
    {
        if (!http.Request.IsHttps || !await csrf.IsRequestValidAsync(http))
            return Results.BadRequest();

        var tenant = Guid.Parse(http.User.FindFirst("tenant_id")!.Value);
        var detail = $"/app/webhooks/{id}";
        try
        {
            var result = await admin.EnableAsync(tenant, id, http.RequestAborted);
            if (result.Endpoint is null)
                return Results.NotFound();
            logger.LogInformation("Webhook endpoint enabled in the app. Tenant {Tenant} Endpoint {Endpoint} User {User}",
                tenant, id, http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value);
            return Results.LocalRedirect($"{detail}?enable=ok");
        }
        catch (Exception) when (!http.RequestAborted.IsCancellationRequested)
        {
            logger.LogError("Webhook enable failed. Trace {TraceId}", http.TraceIdentifier);
            return Results.LocalRedirect($"{detail}?enable=error");
        }
    }
}
