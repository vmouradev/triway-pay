namespace Triway.Pay.Modules.Identity.Domain;

public enum AuthorizationDecision
{
    Allowed = 1,
    Unauthenticated = 401,
    Forbidden = 403,
    NotFound = 404
}

public sealed class AuthorizationPolicy
{
    private readonly TimeProvider _clock;

    private readonly PlatformTenant? _platform;

    public AuthorizationPolicy(TimeProvider clock, PlatformTenant? platform = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        _platform = platform;
    }

    public AuthorizationDecision Authorize(Principal? principal, ApiClient? client, Tenant? tenant,
        string? requiredScope, TenantId? resourceTenantId)
    {
        if (principal is null || client is null ||
            client.TenantId != principal.TenantId || client.ClientId != principal.ClientId)
            return AuthorizationDecision.Unauthenticated;

        if (client.RevokedAtUtc is { } revokedAtUtc && revokedAtUtc <= _clock.GetUtcNow())
            return AuthorizationDecision.Unauthenticated;

        if (tenant is null || tenant.Id != principal.TenantId || tenant.Status != TenantStatus.Active)
            return AuthorizationDecision.Forbidden;

        if (requiredScope is null || !Scopes.IsKnown(requiredScope) || !client.Scopes.Contains(requiredScope) ||
            !Scopes.IsAllowedFor(client, _platform))
            return AuthorizationDecision.Forbidden;

        return resourceTenantId == principal.TenantId
            ? AuthorizationDecision.Allowed
            : AuthorizationDecision.NotFound;
    }
}
