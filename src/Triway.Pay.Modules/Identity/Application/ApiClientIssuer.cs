using System.Buffers.Text;
using System.Security.Cryptography;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Identity.Application;

public sealed class IssuedApiClient(ApiClient client, string token)
{
    public ApiClient Client { get; } = client;
    private string? _token = token;

    public string TakeToken() => Interlocked.Exchange(ref _token, null)
        ?? throw new InvalidOperationException("Token já entregue.");
}

/// <summary>O chamador autoriza tenant e escopos. Actor identifica o autor autenticado quando disponível.</summary>
public sealed class ApiClientIssuer(IApiCredentialStore store, TimeProvider clock, PlatformTenant? platform = null)
{
    public async Task<IssuedApiClient> IssueAsync(TenantId tenantId, IEnumerable<string> scopes,
        CancellationToken ct = default, Guid? actor = null)
    {
        var client = Validated(tenantId, scopes);
        var issued = Generate(client, out var hash);
        await store.InsertAsync(client, hash, clock.GetUtcNow(), ct, actor);
        return issued;
    }

    /// <summary>Como IssueAsync, mas devolve null, sem efeito, se o tenant já tem maxActive credenciais ativas.</summary>
    public async Task<IssuedApiClient?> IssueLimitedAsync(TenantId tenantId, IEnumerable<string> scopes, int maxActive,
        CancellationToken ct = default, Guid? actor = null)
    {
        var client = Validated(tenantId, scopes);
        var issued = Generate(client, out var hash);
        return await store.InsertLimitedAsync(client, hash, clock.GetUtcNow(), maxActive, ct, actor) ? issued : null;
    }

    private ApiClient Validated(TenantId tenantId, IEnumerable<string> scopes)
    {
        var client = NewClient(tenantId, scopes);
        if (client.Scopes.Any(scope => !Scopes.IsKnown(scope)))
            throw new ArgumentException("Escopo desconhecido.", nameof(scopes));
        if (!Scopes.IsAllowedFor(client, platform))
            throw new ArgumentException("Escopos de operação exigem credencial exclusiva da plataforma.", nameof(scopes));
        return client;
    }

    public Task<RotationResult> RotateAsync(TenantId tenant, Guid clientId, CancellationToken ct = default,
        Guid? actor = null) => RotateAsync(tenant, clientId, TimeSpan.FromHours(24), ct, actor);

    /// <summary>
    /// Com callerScopes, só rotaciona credencial cujos escopos o chamador possui e sem ops: (senão NotFound, igual a
    /// inexistente). Com maxActive, aplica o limite de credenciais ativas do tenant (LimitReached).
    /// </summary>
    public async Task<RotationResult> RotateAsync(TenantId tenant, Guid clientId, TimeSpan grace,
        CancellationToken ct = default, Guid? actor = null, IReadOnlySet<string>? callerScopes = null,
        int? maxActive = null)
    {
        if (grace < TimeSpan.Zero || grace > TimeSpan.FromDays(7))
            throw new ArgumentOutOfRangeException(nameof(grace));

        IssuedApiClient? issued = null;
        RotationDecision Decide(ApiClient original)
        {
            if (original.TenantId != tenant || original.ClientId != clientId)
                return new(RotationOutcome.NotFound);
            if (callerScopes is not null && !CredentialScopeRules.TryDelegate(original.Scopes, callerScopes, out _))
                return new(RotationOutcome.NotFound);
            if (original.RevokedAtUtc.HasValue)
                return new(RotationOutcome.Conflict);
            if (original.Scopes.Any(scope => !Scopes.IsKnown(scope)) || !Scopes.IsAllowedFor(original, platform))
                return new(RotationOutcome.InvalidScopes);

            var client = NewClient(tenant, original.Scopes);
            issued = Generate(client, out var hash);
            return new(RotationOutcome.Rotated, new(client, hash, clock.GetUtcNow(), grace));
        }

        var outcome = await store.RotateAsync(tenant, clientId, Decide, ct, actor, maxActive);
        return new(outcome, outcome == RotationOutcome.Rotated ? issued : null);
    }

    public Task<bool> RevokeAsync(TenantId tenantId, Guid clientId, CancellationToken ct = default,
        Guid? actor = null) => store.RevokeAsync(tenantId, clientId, clock.GetUtcNow(), ct, actor);

    private static ApiClient NewClient(TenantId tenant, IEnumerable<string> scopes)
    {
        var id = Guid.NewGuid();
        return new(tenant, id, id.ToString("N"), scopes);
    }

    private static IssuedApiClient Generate(ApiClient client, out byte[] hash)
    {
        var secret = RandomNumberGenerator.GetBytes(32);
        try
        {
            hash = SHA256.HashData(secret);
            return new(client, $"tpk_{client.ClientId:N}_{Base64Url.EncodeToString(secret)}");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }
}
