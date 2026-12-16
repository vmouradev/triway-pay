using Triway.Pay.Modules.Connect.Domain;
using Triway.Pay.Modules.Connect.Fake;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Connect.Tests;

public class ProviderAccountTests
{
    private readonly TenantId tenant = new(Guid.NewGuid());
    private readonly Guid accountId = Guid.NewGuid();

    [Fact]
    public void Account_rejects_invalid_identity_metadata_and_capabilities()
    {
        Assert.Throws<ArgumentException>(() => new ProviderAccount(default, accountId, "fake", "ref", []));
        Assert.Throws<ArgumentException>(() => new ProviderAccount(tenant, Guid.Empty, "fake", "ref", []));
        Assert.Throws<ArgumentException>(() => new ProviderAccount(tenant, accountId, " ", "ref", []));
        Assert.Throws<ArgumentException>(() => new ProviderAccount(tenant, accountId, "fake", "", []));
        Assert.Throws<ArgumentNullException>(() => new ProviderAccount(tenant, accountId, "fake", "ref", null!));
        Assert.ThrowsAny<ArgumentException>(() => new ProviderAccount(tenant, accountId, "fake", "ref",
            [(ProviderCapability)99]));
    }

    [Fact]
    public void Account_preserves_an_immutable_capability_set_and_hides_the_secret_reference()
    {
        ProviderCapability[] capabilities = [ProviderCapability.Pix, ProviderCapability.Pix];
        var account = new ProviderAccount(tenant, accountId, "fake", "test-reference", capabilities);
        capabilities[0] = ProviderCapability.Refund;

        Assert.Equal("test-reference", account.SecretRef);
        Assert.Equal([ProviderCapability.Pix], account.Capabilities);
        Assert.DoesNotContain(account.SecretRef, account.ToString());
    }

    [Fact]
    public void Resolver_grants_only_the_registered_tenant_and_required_capability()
    {
        var account = new ProviderAccount(tenant, accountId, "fake", "ref", [ProviderCapability.Pix]);
        var otherTenant = new TenantId(Guid.NewGuid());
        var otherAccount = new ProviderAccount(otherTenant, accountId, "fake", "other-ref",
            [ProviderCapability.Refund]);
        var adapter = new FakePaymentProvider();
        var registry = new ProviderRegistry([(account, adapter), (otherAccount, new FakePaymentProvider())]);

        var allowed = registry.Resolve(tenant, accountId, ProviderCapability.Pix);
        Assert.Equal(ProviderResolutionStatus.Resolved, allowed.Status);
        Assert.Same(adapter, allowed.Adapter);

        var denied = registry.Resolve(tenant, accountId, ProviderCapability.Refund);
        Assert.Equal(ProviderResolutionStatus.CapabilityDenied, denied.Status);
        Assert.Null(denied.Adapter);
        Assert.Null(registry.Resolve(tenant, accountId, (ProviderCapability)99).Adapter);

        var foreign = registry.Resolve(new TenantId(Guid.NewGuid()), accountId, ProviderCapability.Pix);
        Assert.Equal(registry.Resolve(tenant, Guid.NewGuid(), ProviderCapability.Pix), foreign);
        Assert.Equal(ProviderResolutionStatus.NotFound, foreign.Status);
        Assert.Null(foreign.Adapter);
    }

    [Fact]
    public void Registry_rejects_duplicate_accounts_and_shared_adapter_instances()
    {
        var account = new ProviderAccount(tenant, accountId, "fake", "ref", [ProviderCapability.Pix]);
        var other = new ProviderAccount(new TenantId(Guid.NewGuid()), accountId, "fake", "ref",
            [ProviderCapability.Pix]);
        var adapter = new FakePaymentProvider();

        Assert.Throws<ArgumentException>(() => new ProviderRegistry([(account, adapter), (account, new FakePaymentProvider())]));
        Assert.Throws<ArgumentException>(() => new ProviderRegistry([(account, adapter), (other, adapter)]));
    }
}
