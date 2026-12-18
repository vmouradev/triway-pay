using System.Buffers.Text;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Api.Tests;

// Achados 3 e 4 da revisão independente do B05p.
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
    public async Task TransientDatabaseFailureIsRethrownInsteadOfBecomingAnInvalidCredential()
    {
        var store = new ThrowingStore(new TimeoutException());

        await Assert.ThrowsAsync<TimeoutException>(() => new ApiCredentialAuthenticator(store, TimeProvider.System,
            transientFailures: new TimeoutIsTransient()).AuthenticateAsync(Token(Guid.NewGuid()), CancellationToken.None));
    }

    [Fact]
    public async Task NonTransientDatabaseFailureStillFailsClosedWhenADetectorIsPresent()
    {
        var store = new ThrowingStore(new InvalidOperationException("password=abc123"));

        var context = await new ApiCredentialAuthenticator(store, TimeProvider.System,
            transientFailures: new TimeoutIsTransient()).AuthenticateAsync(Token(Guid.NewGuid()), CancellationToken.None);

        Assert.Null(context);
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

    [Fact]
    public async Task CachedCredentialIsServedOnTransientFailureOnlyWithinTheGrace()
    {
        var clock = new TickClock();
        var store = new FlakyStore();
        var auth = Auth(store, clock, 60);
        var id = Guid.NewGuid();

        Assert.NotNull(await auth.AuthenticateAsync(Token(id), default));
        store.IsDown = true;
        clock.Now = clock.Now.AddSeconds(59);
        Assert.NotNull(await auth.AuthenticateAsync(Token(id), default));
        Assert.Equal(1, store.UsageAttempts);
        clock.Now = clock.Now.AddSeconds(2);
        await Assert.ThrowsAsync<TimeoutException>(() => auth.AuthenticateAsync(Token(id), default));
    }

    [Fact]
    public async Task WrongSecretIsRejectedDuringAnOutageAndDoesNotEvictTheCachedCredential()
    {
        var store = new FlakyStore();
        var auth = Auth(store, new TickClock(), 60);
        var id = Guid.NewGuid();
        Assert.NotNull(await auth.AuthenticateAsync(Token(id), default));
        store.IsDown = true;

        Assert.Null(await auth.AuthenticateAsync(TokenWith(id, 1), default));
        Assert.NotNull(await auth.AuthenticateAsync(Token(id), default));
    }

    [Fact]
    public async Task RevokedCredentialIsEvictedSoAnOutageCannotResurrectIt()
    {
        var clock = new TickClock();
        var store = new FlakyStore();
        var auth = Auth(store, clock, 60);
        var id = Guid.NewGuid();
        Assert.NotNull(await auth.AuthenticateAsync(Token(id), default));
        store.RevokedAt = clock.Now.AddSeconds(-1);

        Assert.Null(await auth.AuthenticateAsync(Token(id), default));
        store.IsDown = true;
        await Assert.ThrowsAsync<TimeoutException>(() => auth.AuthenticateAsync(Token(id), default));
    }

    [Fact]
    public async Task UnknownCredentialIsNeverServedFromTheCache()
    {
        var store = new FlakyStore { IsDown = true };

        await Assert.ThrowsAsync<TimeoutException>(() =>
            Auth(store, new TickClock(), 60).AuthenticateAsync(Token(Guid.NewGuid()), default));
    }

    [Fact]
    public async Task FreshCacheServesRepeatedCallsWithoutTheStoreAndNeverExtendsItsOwnWindow()
    {
        var clock = new TickClock();
        var store = new FlakyStore();
        var auth = Auth(store, clock, 0, 5);
        var id = Guid.NewGuid();

        Assert.NotNull(await auth.AuthenticateAsync(Token(id), default));
        clock.Now = clock.Now.AddSeconds(3);
        Assert.NotNull(await auth.AuthenticateAsync(Token(id), default));
        Assert.Equal(1, store.Finds);
        clock.Now = clock.Now.AddSeconds(3);
        Assert.NotNull(await auth.AuthenticateAsync(Token(id), default));
        Assert.Equal(2, store.Finds);
    }

    [Fact]
    public async Task RevocationReachesTheFreshCacheOnlyAfterItsWindowAndWrongSecretsNeverHitIt()
    {
        var clock = new TickClock();
        var store = new FlakyStore();
        var auth = Auth(store, clock, 0, 5);
        var id = Guid.NewGuid();
        Assert.NotNull(await auth.AuthenticateAsync(Token(id), default));
        store.RevokedAt = clock.Now.AddSeconds(-1);

        Assert.Null(await auth.AuthenticateAsync(TokenWith(id, 1), default));
        Assert.NotNull(await auth.AuthenticateAsync(Token(id), default));
        clock.Now = clock.Now.AddSeconds(5);
        Assert.Null(await auth.AuthenticateAsync(Token(id), default));
        Assert.Null(await auth.AuthenticateAsync(Token(id), default));
        Assert.Equal(3, store.Finds);
    }

    [Fact]
    public async Task DisabledFreshCacheAlwaysAsksTheStore()
    {
        var store = new FlakyStore();
        var auth = Auth(store, new TickClock(), 60);
        var id = Guid.NewGuid();

        await auth.AuthenticateAsync(Token(id), default);
        await auth.AuthenticateAsync(Token(id), default);

        Assert.Equal(2, store.Finds);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("31")]
    [InlineData("abc")]
    public void InvalidFreshWindowRefusesToStart(string value)
    {
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder();
        builder.Configuration[CredentialOutageCache.FreshKey] = value;

        Assert.Throws<RateLimitConfigurationException>(() =>
        {
            CredentialOutageCache.ValidateConfiguration(builder.Configuration);
        });
    }

    [Theory]
    [InlineData("0")]
    [InlineData("3601")]
    [InlineData("abc")]
    [InlineData(" 5")]
    [InlineData("-1")]
    public void InvalidGraceRefusesToStart(string value)
    {
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder();
        builder.Configuration[CredentialOutageCache.Key] = value;

        Assert.Throws<RateLimitConfigurationException>(() =>
        {
            CredentialOutageCache.ValidateConfiguration(builder.Configuration);
        });
    }

    [Fact]
    public void AbsentGraceDisablesTheCache()
    {
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder();

        Assert.False(CredentialOutageCache.From(builder.Configuration, TimeProvider.System).IsEnabled);
    }

    private static ApiCredentialAuthenticator Auth(IApiCredentialStore store, TimeProvider clock, int graceSeconds,
        int freshSeconds = 0) =>
        new(store, clock, null, new TimeoutIsTransient(),
            new CredentialOutageCache(TimeSpan.FromSeconds(graceSeconds), clock, TimeSpan.FromSeconds(freshSeconds)));

    private static string TokenWith(Guid id, byte fill) =>
        $"tpk_{id:N}_{Base64Url.EncodeToString(Enumerable.Repeat(fill, 32).ToArray())}";

    private sealed class TickClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch.AddDays(1);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FlakyStore : IApiCredentialStore
    {
        public bool IsDown { get; set; }
        public DateTimeOffset? RevokedAt { get; set; }
        public int UsageAttempts { get; private set; }
        public int Finds { get; private set; }

        public Task<StoredApiCredential?> FindByClientIdAsync(Guid clientId, CancellationToken ct)
        {
            Finds++;
            if (IsDown)
                throw new TimeoutException();
            var tenant = new TenantId(Guid.Parse("11111111-1111-1111-1111-111111111111"));
            return Task.FromResult<StoredApiCredential?>(new(new(tenant, clientId, "ref", [], RevokedAt),
                new(tenant, TenantStatus.Active), System.Security.Cryptography.SHA256.HashData(new byte[32])));
        }

        public Task RecordUseAsync(TenantId tenantId, Guid clientId, DateTimeOffset now, CancellationToken ct)
        {
            UsageAttempts++;
            return Task.CompletedTask;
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

    private sealed class TimeoutIsTransient : Triway.Pay.SharedKernel.ITransientFailureDetector
    {
        public bool IsTransient(Exception failure) => failure is TimeoutException;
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
