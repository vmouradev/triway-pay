using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Identity.Tests;

public sealed class ApiClientRotationTests
{
    private readonly TenantId tenant = new(Guid.NewGuid());
    private readonly Guid id = Guid.NewGuid();

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(null)]
    public async Task PreservesIdentityBoundaryAndDeliversOnce(int? days)
    {
        var original = new ApiClient(tenant, id, "ref", [Scopes.PaymentsRead, Scopes.LedgerRead]);
        var store = new Store(original);
        var issuer = new ApiClientIssuer(store, TimeProvider.System);
        var result = days.HasValue ? await issuer.RotateAsync(tenant, id, TimeSpan.FromDays(days.Value))
            : await issuer.RotateAsync(tenant, id);
        Assert.Equal(RotationOutcome.Rotated, result.Outcome);
        var issued = Assert.IsType<IssuedApiClient>(result.Issued);
        Assert.Equal(tenant, issued.Client.TenantId);
        Assert.NotEqual(id, issued.Client.ClientId);
        Assert.True(original.Scopes.SetEquals(issued.Client.Scopes));
        Assert.Same(issued.Client, store.Change!.Client);
        Assert.Equal(TimeSpan.FromDays(days ?? 1), store.Change.Grace);
        Assert.Equal(80, issued.TakeToken().Length);
        Assert.Throws<InvalidOperationException>(() => issued.TakeToken());
    }

    [Fact]
    public async Task InvalidGraceNeverTouchesStorage()
    {
        var store = new Store(new(tenant, id, "ref", []));
        var issuer = new ApiClientIssuer(store, TimeProvider.System);
        foreach (var grace in new[] { TimeSpan.FromTicks(-1), TimeSpan.FromDays(7).Add(TimeSpan.FromTicks(1)) })
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => issuer.RotateAsync(tenant, id, grace));
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task RejectsWrongTenantRevokedScheduledAndInvalidScopes()
    {
        async Task Reject(ApiClient original, RotationOutcome expected)
        {
            var store = new Store(original);
            var issuer = new ApiClientIssuer(store, TimeProvider.System, new PlatformTenant(tenant.Value));
            var result = await issuer.RotateAsync(tenant, id);
            Assert.Equal(expected, result.Outcome);
            Assert.Null(result.Issued);
            Assert.Null(store.Change);
        }

        await Reject(new(new(Guid.NewGuid()), id, "ref", []), RotationOutcome.NotFound);
        foreach (var offset in new[] { -1, 1 })
            await Reject(new(tenant, id, "ref", [], DateTimeOffset.UtcNow.AddDays(offset)), RotationOutcome.Conflict);
        await Reject(new(tenant, id, "ref", ["unknown"]), RotationOutcome.InvalidScopes);
        await Reject(new(tenant, id, "ref", [Scopes.OutboxRead, Scopes.PaymentsRead]), RotationOutcome.InvalidScopes);
    }

    [Theory]
    [InlineData(Scopes.PaymentsWrite, false)]
    [InlineData(Scopes.OutboxRead, false)]
    [InlineData(Scopes.PaymentsRead, true)]
    public async Task CallerCanOnlyRotateCredentialsWhoseScopesItHolds(string scope, bool allowed)
    {
        var store = new Store(new(tenant, id, "ref", [scope]));
        var issuer = new ApiClientIssuer(store, TimeProvider.System, new PlatformTenant(tenant.Value));
        HashSet<string> caller = [Scopes.CredentialsManage, Scopes.PaymentsRead, Scopes.OutboxRead];
        var result = await issuer.RotateAsync(tenant, id, TimeSpan.FromHours(1), default, null, caller, 5);
        Assert.Equal(allowed ? RotationOutcome.Rotated : RotationOutcome.NotFound, result.Outcome);
        Assert.Equal(allowed, store.Change is not null);
        Assert.Equal(5, store.MaxActive);
    }

    [Fact]
    public async Task OpsRequiresConfiguredPlatform()
    {
        var store = new Store(new(tenant, id, "ref", [Scopes.OutboxWrite]));
        foreach (var platform in new PlatformTenant?[] { null, new(Guid.NewGuid()) })
            Assert.Equal(RotationOutcome.InvalidScopes,
                (await new ApiClientIssuer(store, TimeProvider.System, platform).RotateAsync(tenant, id)).Outcome);
        Assert.Null(store.Change);
        var issuer = new ApiClientIssuer(store, TimeProvider.System, new PlatformTenant(tenant.Value));
        Assert.Equal(Scopes.OutboxWrite, Assert.Single((await issuer.RotateAsync(tenant, id)).Issued!.Client.Scopes));
    }

    private sealed class Store(ApiClient original) : IApiCredentialStore
    {
        public int Calls { get; private set; }
        public CredentialReplacement? Change { get; private set; }
        public int? MaxActive { get; private set; }

        public Task<RotationOutcome> RotateAsync(TenantId tenantId, Guid clientId,
            Func<ApiClient, RotationDecision> decide, CancellationToken ct, Guid? actor = null, int? maxActive = null)
        {
            Calls++;
            MaxActive = maxActive;
            if (original.TenantId != tenantId || original.ClientId != clientId)
                return Task.FromResult(RotationOutcome.NotFound);
            var decision = decide(original);
            Change = decision.Replacement;
            return Task.FromResult(decision.Outcome);
        }

        public Task<StoredApiCredential?> FindByClientIdAsync(Guid clientId, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task InsertAsync(ApiClient client, byte[] keyHash, DateTimeOffset createdAt, CancellationToken ct,
            Guid? actor = null) => throw new NotSupportedException();
        public Task<bool> InsertLimitedAsync(ApiClient client, byte[] keyHash, DateTimeOffset createdAt, int maxActive,
            CancellationToken ct, Guid? actor = null) => throw new NotSupportedException();
        public Task<bool> RevokeAsync(TenantId tenantId, Guid clientId, DateTimeOffset revokedAt, CancellationToken ct,
            Guid? actor = null) => throw new NotSupportedException();
        public Task RecordUseAsync(TenantId tenantId, Guid clientId, DateTimeOffset now, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
