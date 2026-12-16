using System.Buffers.Text;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Api.Tests;

// Achados 3 e 4 da revisão independente (agy) do B05p.
public sealed class ApiCredentialAuthenticatorFailureTests
{
    private static string Token(Guid id, string format = "N") =>
        $"tpk_{id.ToString(format)}_{Base64Url.EncodeToString(new byte[32])}";

    [Fact]
    public async Task DatabaseFailureFailsClosedWithoutLeakingTheException()
    {
        var store = new ThrowingStore(new InvalidOperationException("password=abc123"));

        var context = await new ApiCredentialAuthenticator(store, TimeProvider.System)
            .AuthenticateAsync(Token(Guid.NewGuid()), CancellationToken.None);

        Assert.Null(context);
        Assert.Equal(1, store.Calls);
    }

    [Fact]
    public async Task CallerCancellationIsNotSwallowedAsAnInvalidCredential()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var store = new ThrowingStore(new OperationCanceledException(cancellation.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ApiCredentialAuthenticator(store, TimeProvider.System)
                .AuthenticateAsync(Token(Guid.NewGuid()), cancellation.Token));
    }

    [Fact]
    public async Task ClientIdMustUseTheCanonicalLowercaseFormToAvoidSecondTokensForTheSameClient()
    {
        var store = new ThrowingStore(new InvalidOperationException("must not be called"));
        var id = Guid.Parse("abcdefab-cdef-abcd-efab-cdefabcdefab");

        Assert.Null(await new ApiCredentialAuthenticator(store, TimeProvider.System)
            .AuthenticateAsync(Token(id).Replace(id.ToString("N"), id.ToString("N").ToUpperInvariant()),
                CancellationToken.None));
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task UsageWriteFailureDoesNotDenyAuthenticationOrLogDetails()
    {
        var store = new ThrowingStore(new InvalidOperationException("sensitive"), true);
        var log = new Log();
        var auth = new ApiCredentialAuthenticator(store, TimeProvider.System, log);
        Assert.NotNull(await auth.AuthenticateAsync(Token(Guid.NewGuid()), default));
        Assert.Equal("api_credential_usage_failed", log.Name);
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    public async Task GraceEndsAtScheduledInstant(int seconds, bool accepted)
    {
        var end = DateTimeOffset.UnixEpoch;
        var store = new ThrowingStore(new InvalidOperationException(), true, end);
        var auth = new ApiCredentialAuthenticator(store, new Clock(end.AddSeconds(seconds)));
        var context = await auth.AuthenticateAsync(Token(Guid.NewGuid()), default);
        Assert.Equal(accepted, context is not null);
        Assert.Equal(accepted ? 1 : 0, store.UsageAttempts);
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Log : Triway.Pay.SharedKernel.IOperationalLog
    {
        public string? Name { get; private set; }
        public void Error(string eventName, IReadOnlyDictionary<string, string> fields)
        {
            Assert.Empty(fields);
            Name = eventName;
            throw new InvalidOperationException("log unavailable");
        }
    }

    private sealed class ThrowingStore(Exception error, bool valid = false, DateTimeOffset? revoked = null) : IApiCredentialStore
    {
        public int Calls { get; private set; }

        public Task<StoredApiCredential?> FindByClientIdAsync(Guid clientId, CancellationToken ct)
        {
            Calls++;
            if (!valid)
                throw error;
            var tenant = new TenantId(Guid.NewGuid());
            return Task.FromResult<StoredApiCredential?>(new(new(tenant, clientId, "ref", [], revoked),
                new(tenant, TenantStatus.Active), System.Security.Cryptography.SHA256.HashData(new byte[32])));
        }

        public Task InsertAsync(ApiClient client, byte[] keyHash, DateTimeOffset createdAt, CancellationToken ct, Guid? actor = null) =>
            throw new NotSupportedException();

        public Task<bool> InsertLimitedAsync(ApiClient client, byte[] keyHash, DateTimeOffset createdAt, int maxActive,
            CancellationToken ct, Guid? actor = null) => throw new NotSupportedException();

        public Task<bool> RevokeAsync(TenantId tenantId, Guid clientId, DateTimeOffset revokedAt,
            CancellationToken ct, Guid? actor = null) => throw new NotSupportedException();

        public Task<RotationOutcome> RotateAsync(TenantId tenantId, Guid clientId,
            Func<ApiClient, RotationDecision> decide, CancellationToken ct, Guid? actor = null, int? maxActive = null) =>
            throw new NotSupportedException();

        public int UsageAttempts { get; private set; }

        public Task RecordUseAsync(TenantId tenantId, Guid clientId, DateTimeOffset now, CancellationToken ct)
        {
            UsageAttempts++;
            throw error;
        }
    }
}
