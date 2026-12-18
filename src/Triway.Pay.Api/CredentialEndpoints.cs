using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Api;

/// <summary>Gestão de credenciais de API (ADR-030). Tenant e autor vêm sempre da identidade autenticada.</summary>
internal static class CredentialEndpoints
{
    internal const string Path = "/v1/credentials";
    private const int DefaultGraceHours = 24;
    private const int MaxGraceHours = 168;

    private static AuthenticatedContext Caller(HttpContext http) => http.Features.GetRequiredFeature<AuthenticatedContext>();

    internal static async Task<IResult> IssueAsync(HttpContext http, [FromServices] ApiClientIssuer issuer,
        CancellationToken ct)
    {
        var (body, error) = await FinancialPostRequest.ReadJsonAsync<IssueRequest>(http.Request, ct, strict: true);
        if (error != null)
            return error;

        var caller = Caller(http);
        if (!CredentialScopeRules.TryDelegate(body?.Scopes, caller.ApiClient.Scopes, out var scopes))
            return Results.UnprocessableEntity();

        var issued = await issuer.IssueLimitedAsync(caller.Tenant.Id, scopes, MaxActive(http), ct, caller.Principal.ClientId);
        return issued is null ? Results.UnprocessableEntity() : Secret(http, StatusCodes.Status201Created, issued);
    }

    internal static async Task<IResult> RotateAsync(Guid clientId, HttpContext http,
        [FromServices] ApiClientIssuer issuer, CancellationToken ct)
    {
        var graceHours = DefaultGraceHours;
        if (HasBody(http.Request))
        {
            var (body, error) = await FinancialPostRequest.ReadJsonAsync<RotateRequest>(http.Request, ct, strict: true);
            if (error != null)
                return error;
            if (body?.GraceHours is { } requested)
                graceHours = requested;
        }
        if (graceHours is < 0 or > MaxGraceHours)
            return Results.BadRequest();

        var caller = Caller(http);
        var result = await issuer.RotateAsync(caller.Tenant.Id, clientId, TimeSpan.FromHours(graceHours), ct,
            caller.Principal.ClientId, caller.ApiClient.Scopes, MaxActive(http));
        http.RequestServices.GetService<CredentialOutageCache>()?.Forget(clientId);
        return result.Outcome switch
        {
            RotationOutcome.Rotated => Secret(http, StatusCodes.Status200OK, result.Issued!, clientId, graceHours),
            RotationOutcome.NotFound => Results.NotFound(),
            RotationOutcome.Conflict => Results.Conflict(),
            RotationOutcome.InvalidScopes or RotationOutcome.LimitReached => Results.UnprocessableEntity(),
            _ => Results.Problem(statusCode: StatusCodes.Status500InternalServerError)
        };
    }

    internal static async Task<IResult> RevokeAsync(Guid clientId, HttpContext http,
        [FromServices] ApiClientIssuer issuer, CancellationToken ct)
    {
        var caller = Caller(http);
        var revoked = await issuer.RevokeAsync(caller.Tenant.Id, clientId, ct, caller.Principal.ClientId);
        http.RequestServices.GetService<CredentialOutageCache>()?.Forget(clientId);
        return revoked ? Results.NoContent() : Results.NotFound();
    }

    private static int MaxActive(HttpContext http) =>
        http.RequestServices.GetService<CredentialLimits>()?.MaxActivePerTenant ?? CredentialLimits.Default;

    // Só a ausência total de corpo usa o padrão de 24 horas; qualquer sinal de corpo é lido e validado.
    private static bool HasBody(HttpRequest request) => request.ContentLength is > 0 ||
        request.Headers.ContainsKey("Transfer-Encoding") || request.Headers.ContainsKey("Content-Type");

    private static IResult Secret(HttpContext http, int status, IssuedApiClient issued, Guid? previous = null,
        int? graceHours = null)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.Pragma = "no-cache";
        var scopes = issued.Client.Scopes.Order(StringComparer.Ordinal).ToArray();
        return previous is null
            ? Results.Json(new { clientId = issued.Client.ClientId, token = issued.TakeToken(), scopes }, statusCode: status)
            : Results.Json(new
            {
                clientId = issued.Client.ClientId, token = issued.TakeToken(), scopes,
                previousClientId = previous, graceHours
            }, statusCode: status);
    }

    private sealed record IssueRequest(string[]? Scopes);
    private sealed record RotateRequest(int? GraceHours);
}
