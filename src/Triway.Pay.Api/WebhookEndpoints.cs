using System.Globalization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Triway.Pay.Modules.Webhooks.Application;
using Triway.Pay.Modules.Webhooks.Domain;

namespace Triway.Pay.Api;

internal static class WebhookEndpoints
{
    internal const string Path = "/v1/webhook-endpoints";

    private static Guid Tenant(HttpContext http) =>
        http.Features.GetRequiredFeature<AuthenticatedContext>().Tenant.Id.Value;

    internal static async Task<IResult> CreateAsync(HttpContext http, [FromServices] IWebhookAdministration admin,
        CancellationToken ct)
    {
        if (!admin.CanIssueSecrets)
            return Unavailable();

        var (body, error) = await FinancialPostRequest.ReadJsonAsync<CreateRequest>(http.Request, ct, strict: true);
        if (error != null)
            return error;
        var result = await admin.CreateAsync(Tenant(http), body?.Url, body?.EventTypes, ct);
        return result.Outcome switch
        {
            CreateEndpointOutcome.Created => Created(http, result.Endpoint!, result.Secret!),
            CreateEndpointOutcome.InvalidRequest => Results.BadRequest(),
            CreateEndpointOutcome.Unavailable => Unavailable(),
            CreateEndpointOutcome.LimitReached => Results.UnprocessableEntity(),
            CreateEndpointOutcome.Conflict => Results.Conflict(),
            CreateEndpointOutcome.Failed => IssueFailed(),
            _ => Unmapped()
        };
    }

    internal static async Task<IResult> ListAsync(HttpContext http, [FromServices] IWebhookAdministration admin,
        CancellationToken ct) => Results.Ok(await admin.ListAsync(Tenant(http), ct));

    internal static async Task<IResult> ReadAsync(Guid id, HttpContext http, [FromServices] IWebhookAdministration admin,
        CancellationToken ct) => await admin.FindAsync(Tenant(http), id, ct) is { } endpoint
            ? Results.Ok(endpoint) : Results.NotFound();

    internal static async Task<IResult> EnableAsync(Guid id, HttpContext http, [FromServices] IWebhookAdministration admin,
        CancellationToken ct) => (await admin.EnableAsync(Tenant(http), id, ct)).Endpoint switch
        {
            EndpointSummary endpoint => Results.Ok(endpoint),
            null => Results.NotFound()
        };

    internal static async Task<IResult> RotateAsync(Guid id, HttpContext http, [FromServices] IWebhookAdministration admin,
        CancellationToken ct)
    {
        var result = await admin.RotateAsync(Tenant(http), id, ct);
        return result.Outcome switch
        {
            RotateSecretOutcome.Rotated => Rotated(http, id, result.Secret!),
            RotateSecretOutcome.NotFound => Results.NotFound(),
            RotateSecretOutcome.Unavailable => Unavailable(),
            RotateSecretOutcome.Conflict => Results.Conflict(),
            RotateSecretOutcome.Failed => IssueFailed(),
            _ => Unmapped()
        };
    }

    internal static async Task<IResult> RetireAsync(Guid id, string keyId, HttpContext http,
        [FromServices] IWebhookAdministration admin, CancellationToken ct)
    {
        var mode = http.Request.Query["immediate"] switch
        {
            [] or ["false"] => RetirementRequest.Scheduled,
            ["true"] => RetirementRequest.Immediate,
            _ => (RetirementRequest?)null
        };
        if (mode is null)
            return Results.BadRequest();

        var outcome = await admin.RetireAsync(Tenant(http), id, keyId, mode.Value, ct);
        return outcome switch
        {
            RetireSecretOutcome.Retired => Results.NoContent(),
            RetireSecretOutcome.NotFound or RetireSecretOutcome.Expired => Results.NotFound(),
            RetireSecretOutcome.Unavailable => Unavailable(),
            RetireSecretOutcome.Conflict => Results.Conflict(),
            _ => throw new ArgumentOutOfRangeException(nameof(outcome))
        };
    }

    private static IResult Created(HttpContext http, EndpointSummary endpoint, EndpointSecret secret)
    {
        PreventCaching(http);
        return Results.Created($"{Path}/{endpoint.Id}",
            new { endpoint.Id, endpoint.Url, endpoint.EventTypes, endpoint.Enabled, secret });
    }

    private static IResult Rotated(HttpContext http, Guid id, EndpointSecret secret)
    {
        PreventCaching(http);
        return Results.Created($"{Path}/{id}/secrets/{secret.KeyId}", new { secret });
    }

    private static void PreventCaching(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.Pragma = "no-cache";
    }

    private static IResult Unavailable() => Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    private static IResult IssueFailed() => Results.Problem(statusCode: StatusCodes.Status500InternalServerError);

    // Outcome not mapped by the switch (value outside the enum): fail closed.
    private static IResult Unmapped() => IssueFailed();

    internal static async Task<IResult> DeliveriesAsync(Guid id, HttpContext http, string? state, string? cursor,
        string? limit, [FromServices] IDeliveryManagement deliveries, CancellationToken ct)
    {
        var size = DeliveryPageSize.Default;
        if (limit != null && !int.TryParse(limit, NumberStyles.Integer, CultureInfo.InvariantCulture, out size))
            return Results.BadRequest();

        var result = await deliveries.ListAsync(Tenant(http), id, state, cursor, size, ct);
        return result.Outcome switch
        {
            ListDeliveriesOutcome.InvalidRequest => Results.BadRequest(),
            ListDeliveriesOutcome.NotFound => Results.NotFound(),
            ListDeliveriesOutcome.Listed => Results.Ok(result.Page),
            _ => Unmapped()
        };
    }

    internal static async Task<IResult> RedeliverAsync(Guid id, Guid deliveryId, HttpContext http,
        [FromServices] IDeliveryManagement deliveries, CancellationToken ct)
    {
        var result = await deliveries.RedeliverAsync(Tenant(http), id, deliveryId, ct);
        return result.Outcome switch
        {
            RedeliveryOutcome.NotFound => Results.NotFound(),
            RedeliveryOutcome.Conflict => Results.Conflict(),
            RedeliveryOutcome.Accepted => Results.Accepted(value: result.Delivery),
            _ => Unmapped()
        };
    }

    private sealed record CreateRequest(string? Url, string[]? EventTypes);
}
