using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Identity.Application;

public interface IApiCredentialStore
{
    Task<StoredApiCredential?> FindByClientIdAsync(Guid clientId, CancellationToken ct);
    Task InsertAsync(ApiClient client, byte[] keyHash, DateTimeOffset createdAt, CancellationToken ct, Guid? actor = null);
    /// <summary>Insere só se o tenant tiver menos de maxActive credenciais ativas; a contagem e a inserção
    /// são serializadas por tenant na mesma transação. Devolve false, sem efeito, ao atingir o limite.</summary>
    Task<bool> InsertLimitedAsync(ApiClient client, byte[] keyHash, DateTimeOffset createdAt, int maxActive,
        CancellationToken ct, Guid? actor = null);
    Task<bool> RevokeAsync(TenantId tenantId, Guid clientId, DateTimeOffset revokedAt, CancellationToken ct, Guid? actor = null);
    Task RecordUseAsync(TenantId tenantId, Guid clientId, DateTimeOffset now, CancellationToken ct);

    /// <summary>Executa a decisão uma vez sob bloqueio da credencial do tenant, na transação de gravação.
    /// Com maxActive, uma rotação que mantém a antiga ativa (graça maior que zero) só ocorre abaixo do limite,
    /// sob o mesmo bloqueio do tenant da emissão limitada; senão devolve LimitReached, sem efeito.</summary>
    Task<RotationOutcome> RotateAsync(TenantId tenantId, Guid clientId, Func<ApiClient, RotationDecision> decide,
        CancellationToken ct, Guid? actor = null, int? maxActive = null);
}

public enum RotationOutcome { NotFound, Conflict, InvalidScopes, Rotated, LimitReached }

public sealed record RotationResult(RotationOutcome Outcome, IssuedApiClient? Issued = null);
public sealed record RotationDecision(RotationOutcome Outcome, CredentialReplacement? Replacement = null);

public sealed class CredentialReplacement(ApiClient client, byte[] keyHash, DateTimeOffset createdAt, TimeSpan grace)
{
    public ApiClient Client { get; } = client;
    public byte[] KeyHash { get; } = keyHash;
    public DateTimeOffset CreatedAt { get; } = createdAt;
    public TimeSpan Grace { get; } = grace;
}

public sealed class StoredApiCredential(ApiClient client, Tenant tenant, byte[] keyHash)
{
    public ApiClient Client { get; } = client;
    public Tenant Tenant { get; } = tenant;
    public ReadOnlySpan<byte> GetKeyHash() => keyHash;
}
