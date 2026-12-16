using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Api;

internal sealed class CredentialAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    ICredentialAuthenticator authenticator, AuthorizationPolicy policy)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    internal const string SchemeName = "TriwayBearer";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var values = Request.Headers.Authorization;
        if (values.Count != 1 || !AuthenticationHeaderValue.TryParse(values[0], out var authorization) ||
            !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            authorization.Parameter is not { Length: > 0 } token ||
            token.Any(c => char.IsWhiteSpace(c) || c == ','))
            return AuthenticateResult.NoResult();

        var identity = await authenticator.AuthenticateAsync(token, Context.RequestAborted);

        // Reuse the credential checks in Identity. The named endpoint policy evaluates the scope.
        if (identity is null || policy.Authorize(identity.Principal, identity.ApiClient, identity.Tenant,
                requiredScope: null, resourceTenantId: null) == AuthorizationDecision.Unauthenticated)
            return AuthenticateResult.Fail("Invalid credentials.");

        Context.Features.Set(identity);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(SchemeName));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName));
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        if (Context.Features.Get<AuthenticatedContext>()?.Tenant.Status != TenantStatus.Suspended)
            return base.HandleForbiddenAsync(properties);

        return Results.Problem(statusCode: StatusCodes.Status403Forbidden,
            extensions: new Dictionary<string, object?> { ["code"] = "tenant_suspended" }).ExecuteAsync(Context);
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer";
        return base.HandleChallengeAsync(properties);
    }
}
