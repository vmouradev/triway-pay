using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Api;

public interface ICredentialAuthenticator
{
    Task<AuthenticatedContext?> AuthenticateAsync(string bearerToken, CancellationToken ct);
}

public sealed record AuthenticatedContext(Principal Principal, ApiClient ApiClient, Tenant Tenant);
