using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;
using Triway.Pay.SharedKernel;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Api;

public sealed class ApiCredentialAuthenticator(IApiCredentialStore store, TimeProvider clock,
    IOperationalLog? log = null, ITransientFailureDetector? transientFailures = null,
    CredentialOutageCache? outageCache = null) : ICredentialAuthenticator
{
    private static readonly byte[] MissingClientHash = new byte[SHA256.HashSizeInBytes];

    public async Task<AuthenticatedContext?> AuthenticateAsync(string bearerToken, CancellationToken ct)
    {
        if (bearerToken is not { Length: 80 } || !bearerToken.StartsWith("tpk_", StringComparison.Ordinal) ||
            bearerToken[36] != '_' || !Guid.TryParseExact(bearerToken.AsSpan(4, 32), "N", out var id) ||
            id == Guid.Empty || !bearerToken.AsSpan(4, 32).SequenceEqual(id.ToString("N")) ||
            !TryHashSecret(bearerToken.AsSpan(37), out var hash))
            return null;

        try
        {
            var (stored, source) = await FindAsync(id, ct);
            var isUsable = stored is not null && stored.Client.ClientId == id && stored.Client.TenantId == stored.Tenant.Id &&
                !(stored.Client.RevokedAtUtc is { } revoked && revoked <= clock.GetUtcNow());
            if (!isUsable)
                outageCache?.Forget(id);

            var matches = CryptographicOperations.FixedTimeEquals(hash,
                stored is null ? MissingClientHash : stored.GetKeyHash());
            if (!matches || stored is null || !isUsable)
                return null;

            if (source != Source.Stale)
            {
                if (source == Source.Store)
                    outageCache?.Remember(id, stored);
                try
                {
                    await store.RecordUseAsync(stored.Tenant.Id, id, clock.GetUtcNow(), ct);
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    log?.TryError("api_credential_usage_failed", null, new Dictionary<string, string>());
                }
            }

            var principal = Principal.FromAuthenticatedIdentity(stored.Tenant.Id, id);
            return new(principal, stored.Client, stored.Tenant);
        }
        catch (Exception failure) when (!ct.IsCancellationRequested)
        {
            if (transientFailures?.IsTransient(failure) == true)
                throw;

            return null;
        }
    }

    private enum Source { Store, Fresh, Stale }

    private async Task<(StoredApiCredential? Stored, Source Source)> FindAsync(Guid id, CancellationToken ct)
    {
        if (outageCache?.TryGetFresh(id) is { } fresh)
            return (fresh, Source.Fresh);

        try
        {
            return (await store.FindByClientIdAsync(id, ct), Source.Store);
        }
        catch (Exception failure) when (!ct.IsCancellationRequested && transientFailures?.IsTransient(failure) == true &&
            outageCache?.TryGet(id) is { } cached)
        {
            return (cached, Source.Stale);
        }
    }

    private static bool TryHashSecret(ReadOnlySpan<char> encoded, out byte[] hash)
    {
        hash = [];
        Span<byte> secret = stackalloc byte[32];
        Span<char> canonical = stackalloc char[43];
        try
        {
            if (Base64Url.DecodeFromChars(encoded, secret, out var consumed, out var written) != OperationStatus.Done ||
                consumed != encoded.Length || written != secret.Length ||
                Base64Url.EncodeToChars(secret, canonical) != canonical.Length || !canonical.SequenceEqual(encoded))
                return false;

            hash = SHA256.HashData(secret);
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            canonical.Clear();
        }
    }
}
