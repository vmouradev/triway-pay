using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Identity.Tests;

public sealed class CredentialManagementTests
{
    private static readonly HashSet<string> Caller =
        [Scopes.CredentialsManage, Scopes.PaymentsRead, Scopes.PaymentsWrite];

    [Fact]
    public void DelegatesOnlyASubsetOfTheCallerScopes()
    {
        Assert.True(CredentialScopeRules.TryDelegate([Scopes.PaymentsRead, Scopes.PaymentsRead], Caller, out var scopes));
        Assert.Equal([Scopes.PaymentsRead], scopes);
        Assert.True(CredentialScopeRules.TryDelegate([Scopes.PaymentsRead, Scopes.PaymentsWrite], Caller, out _));
    }

    [Theory]
    [InlineData("ledger:read")]
    [InlineData("ops:outbox:read")]
    [InlineData("ops:outbox:write")]
    [InlineData("unknown:scope")]
    [InlineData("")]
    [InlineData(null)]
    public void RejectsEscalationOperationsUnknownAndBlankScopes(string? scope)
    {
        Assert.False(CredentialScopeRules.TryDelegate([Scopes.PaymentsRead, scope!], Caller, out var scopes));
        Assert.Empty(scopes);
    }

    [Fact]
    public void NeverDelegatesOperationsEvenWhenTheCallerHoldsThem()
    {
        HashSet<string> platform = [Scopes.OutboxRead, Scopes.OutboxWrite];
        Assert.False(CredentialScopeRules.TryDelegate([Scopes.OutboxRead], platform, out _));
    }

    [Fact]
    public void CredentialsManageNeedsTheCallerToHoldIt()
    {
        HashSet<string> withoutIt = [Scopes.PaymentsRead];
        Assert.False(CredentialScopeRules.TryDelegate([Scopes.CredentialsManage], withoutIt, out _));
        Assert.True(CredentialScopeRules.TryDelegate([Scopes.CredentialsManage], Caller, out _));
    }

    [Fact]
    public void RejectsNullEmptyAndOversizedRequests()
    {
        Assert.False(CredentialScopeRules.TryDelegate(null, Caller, out _));
        Assert.False(CredentialScopeRules.TryDelegate([], Caller, out _));
        var many = Enumerable.Repeat(Scopes.PaymentsRead, CredentialScopeRules.MaxRequested + 1);
        Assert.False(CredentialScopeRules.TryDelegate(many, Caller, out _));
    }

    [Fact]
    public void NoUserRoleGrantsCredentialsManage()
    {
        var platform = new PlatformTenant(Guid.NewGuid());
        foreach (var role in Enum.GetValues<UserRole>())
        {
            var user = new UserIdentity(new(Guid.NewGuid()), Guid.NewGuid(), [role]);
            Assert.DoesNotContain(Scopes.CredentialsManage, user.ScopesFor(platform));
        }
    }

    [Fact]
    public async Task IssuerAcceptsCredentialsManageButNotMixedWithOperations()
    {
        var tenant = new TenantId(Guid.NewGuid());
        var store = new LimitedStore(true);
        var issuer = new ApiClientIssuer(store, TimeProvider.System, new PlatformTenant(tenant.Value));
        var issued = await issuer.IssueAsync(tenant, [Scopes.CredentialsManage]);
        Assert.Equal([Scopes.CredentialsManage], issued.Client.Scopes);
        await Assert.ThrowsAsync<ArgumentException>(() => issuer.IssueAsync(tenant, [Scopes.CredentialsManage, Scopes.OutboxRead]));
    }

    [Fact]
    public async Task LimitedIssueReturnsNullWithoutSecretWhenTheStoreRefuses()
    {
        var tenant = new TenantId(Guid.NewGuid());
        var actor = Guid.NewGuid();
        var accepting = new LimitedStore(true);
        var issued = await new ApiClientIssuer(accepting, TimeProvider.System)
            .IssueLimitedAsync(tenant, [Scopes.PaymentsRead], 20, default, actor);
        Assert.NotNull(issued);
        Assert.Equal((20, actor), (accepting.Max, accepting.Actor));
        Assert.Null(await new ApiClientIssuer(new LimitedStore(false), TimeProvider.System)
            .IssueLimitedAsync(tenant, [Scopes.PaymentsRead], 1));
        await Assert.ThrowsAsync<ArgumentException>(() => new ApiClientIssuer(accepting, TimeProvider.System)
            .IssueLimitedAsync(tenant, ["bogus"], 5));
    }

    private sealed class LimitedStore(bool accept) : IApiCredentialStore
    {
        public int Max { get; private set; }
        public Guid? Actor { get; private set; }

        public Task<bool> InsertLimitedAsync(ApiClient client, byte[] keyHash, DateTimeOffset createdAt, int maxActive,
            CancellationToken ct, Guid? actor = null)
        {
            (Max, Actor) = (maxActive, actor);
            return Task.FromResult(accept);
        }

        public Task InsertAsync(ApiClient client, byte[] keyHash, DateTimeOffset createdAt, CancellationToken ct,
            Guid? actor = null) => Task.CompletedTask;
        public Task<StoredApiCredential?> FindByClientIdAsync(Guid clientId, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<bool> RevokeAsync(TenantId tenantId, Guid clientId, DateTimeOffset revokedAt, CancellationToken ct,
            Guid? actor = null) => throw new NotSupportedException();
        public Task RecordUseAsync(TenantId tenantId, Guid clientId, DateTimeOffset now, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<RotationOutcome> RotateAsync(TenantId tenantId, Guid clientId,
            Func<ApiClient, RotationDecision> decide, CancellationToken ct, Guid? actor = null, int? maxActive = null) =>
            throw new NotSupportedException();
    }
}
