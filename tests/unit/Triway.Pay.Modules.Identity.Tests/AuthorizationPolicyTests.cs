using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Identity.Tests;

public class AuthorizationPolicyTests
{
    private static readonly TenantId TenantA = new(Guid.Parse("11111111-1111-1111-1111-111111111111"));
    private static readonly TenantId TenantB = new(Guid.Parse("22222222-2222-2222-2222-222222222222"));
    private static readonly Guid ClientId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid OtherClientId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly DateTimeOffset RevocationTime = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    private readonly Tenant _tenant = new(TenantA, TenantStatus.Active);
    private readonly Principal _principal = Principal.FromAuthenticatedIdentity(TenantA, ClientId);
    private readonly TestClock _clock = new(RevocationTime.AddTicks(-1));

    [Theory]
    [InlineData(Scopes.PaymentsRead, "payments:read")]
    [InlineData(Scopes.PaymentsWrite, "payments:write")]
    [InlineData(Scopes.RefundsWrite, "refunds:write")]
    [InlineData(Scopes.LedgerRead, "ledger:read")]
    [InlineData(Scopes.AuditRead, "audit:read")]
    [InlineData(Scopes.ReconciliationRead, "reconciliation:read")]
    [InlineData(Scopes.ReconciliationDecide, "reconciliation:decide")]
    [InlineData(Scopes.ReconciliationWrite, "reconciliation:write")]
    [InlineData(Scopes.AiQuery, "ai:query")]
    public void Allows_matching_tenant_client_and_scope(string scope, string contractValue)
    {
        Assert.Equal(contractValue, scope);
        var client = new ApiClient(TenantA, ClientId, "test-key-reference", [scope]);

        Assert.Equal(AuthorizationDecision.Allowed,
            new AuthorizationPolicy(_clock).Authorize(_principal, client, _tenant, scope, TenantA));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Rejects_missing_principal_or_client(bool isPrincipalMissing)
    {
        var principal = isPrincipalMissing ? null : _principal;
        var client = isPrincipalMissing ? NewClient() : null;

        Assert.Equal(AuthorizationDecision.Unauthenticated,
            new AuthorizationPolicy(_clock).Authorize(principal, client, _tenant, Scopes.PaymentsRead, TenantA));
    }

    [Fact]
    public void Rejects_client_id_that_does_not_match_authenticated_identity() =>
        Assert.Equal(AuthorizationDecision.Unauthenticated, Authorize(NewClient(clientId: OtherClientId)));

    [Fact]
    public void Rejects_client_tenant_that_does_not_match_authenticated_identity() =>
        Assert.Equal(AuthorizationDecision.Unauthenticated, Authorize(NewClient(tenantId: TenantB)));

    [Fact]
    public void Rejects_tenant_that_does_not_match_authenticated_identity() =>
        Assert.Equal(AuthorizationDecision.Forbidden,
            Authorize(NewClient(), tenant: new Tenant(TenantB, TenantStatus.Active)));

    [Fact]
    public void Rejects_suspended_tenant() =>
        Assert.Equal(AuthorizationDecision.Forbidden,
            Authorize(NewClient(), tenant: new Tenant(TenantA, TenantStatus.Suspended)));

    [Fact]
    public void Rejects_missing_tenant() =>
        Assert.Equal(AuthorizationDecision.Forbidden,
            new AuthorizationPolicy(_clock).Authorize(_principal, NewClient(), null, Scopes.PaymentsRead, TenantA));

    [Theory]
    [InlineData(Scopes.PaymentsWrite)]
    [InlineData("PAYMENTS:READ")]
    [InlineData("payments:*")]
    [InlineData("")]
    [InlineData(null)]
    public void Rejects_missing_or_invalid_required_scope(string? scope) =>
        Assert.Equal(AuthorizationDecision.Forbidden, Authorize(NewClient(), scope: scope));

    [Fact]
    public void Rejects_unknown_scope_even_when_client_has_it()
    {
        var client = new ApiClient(TenantA, ClientId, "test-key-reference", ["unknown:read"]);
        Assert.Equal(AuthorizationDecision.Forbidden, Authorize(client, scope: "unknown:read"));
    }

    [Fact]
    public void Copies_client_scopes_when_created()
    {
        string[] scopes = [Scopes.PaymentsRead];
        var client = new ApiClient(TenantA, ClientId, "test-key-reference", scopes);
        scopes[0] = Scopes.PaymentsWrite;

        Assert.Equal(AuthorizationDecision.Allowed, Authorize(client));
        Assert.Equal(AuthorizationDecision.Forbidden, Authorize(client, scope: Scopes.PaymentsWrite));
    }

    [Fact]
    public void Rejects_client_at_and_after_revocation_time()
    {
        var client = NewClient(revokedAtUtc: RevocationTime.ToOffset(TimeSpan.FromHours(-3)));

        Assert.Equal(RevocationTime, client.RevokedAtUtc);
        Assert.Equal(TimeSpan.Zero, client.RevokedAtUtc!.Value.Offset);
        Assert.Equal(AuthorizationDecision.Allowed, Authorize(client));

        _clock.UtcNow = RevocationTime;
        Assert.Equal(AuthorizationDecision.Unauthenticated, Authorize(client));

        _clock.UtcNow = RevocationTime.AddTicks(1);
        Assert.Equal(AuthorizationDecision.Unauthenticated, Authorize(client));
    }

    [Fact]
    public void TC08_other_tenant_resource_has_same_decision_as_missing_resource()
    {
        var policy = new AuthorizationPolicy(_clock);
        var client = NewClient();
        var crossTenant = policy.Authorize(_principal, client, _tenant, Scopes.PaymentsRead, TenantB);
        var missing = policy.Authorize(_principal, client, _tenant, Scopes.PaymentsRead, null);

        Assert.Equal(AuthorizationDecision.NotFound, crossTenant);
        Assert.Equal(missing, crossTenant);
    }

    [Fact]
    public void Checks_scope_before_resource_visibility()
    {
        var policy = new AuthorizationPolicy(_clock);
        var client = NewClient();

        Assert.Equal(AuthorizationDecision.Forbidden,
            policy.Authorize(_principal, client, _tenant, Scopes.PaymentsWrite, TenantA));
        Assert.Equal(AuthorizationDecision.Forbidden,
            policy.Authorize(_principal, client, _tenant, Scopes.PaymentsWrite, TenantB));
        Assert.Equal(AuthorizationDecision.Forbidden,
            policy.Authorize(_principal, client, _tenant, Scopes.PaymentsWrite, null));
    }

    [Fact]
    public void Rejects_invalid_identity_ids()
    {
        Assert.Throws<ArgumentException>(() => new Tenant(default, TenantStatus.Active));
        Assert.Throws<ArgumentException>(() => NewClient(tenantId: new TenantId(Guid.Empty)));
        Assert.Throws<ArgumentException>(() => NewClient(clientId: Guid.Empty));
        Assert.Throws<ArgumentException>(() => Principal.FromAuthenticatedIdentity(default, ClientId));
        Assert.Throws<ArgumentException>(() => Principal.FromAuthenticatedIdentity(TenantA, Guid.Empty));
    }

    [Fact]
    public void Rejects_unknown_tenant_status() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new Tenant(TenantA, (TenantStatus)999));

    private AuthorizationDecision Authorize(ApiClient client, string? scope = Scopes.PaymentsRead, Tenant? tenant = null) =>
        new AuthorizationPolicy(_clock).Authorize(_principal, client, tenant ?? _tenant, scope, TenantA);

    private static ApiClient NewClient(TenantId? tenantId = null, Guid? clientId = null, DateTimeOffset? revokedAtUtc = null) =>
        new(tenantId ?? TenantA, clientId ?? ClientId, "test-key-reference", [Scopes.PaymentsRead], revokedAtUtc);

    private sealed class TestClock(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
