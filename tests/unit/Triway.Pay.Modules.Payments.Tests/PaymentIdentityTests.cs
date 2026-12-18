using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Tests;

public sealed class PaymentIdentityTests
{
    [Fact]
    public void IdentityIsStableAndUsesAllThreeExactFields()
    {
        var tenant = new TenantId(Guid.Parse("01234567-89ab-cdef-0123-456789abcdef"));
        var id = PaymentIdentity.For(tenant, "payments.create", "abc");
        Assert.Equal(Guid.Parse("3e7c4329-c6a6-8f83-9b8c-09ee42dac468"), id);
        Assert.Equal(id, PaymentIdentity.For(tenant, "payments.create", "abc"));
        Assert.NotEqual(id, PaymentIdentity.For(new(Guid.NewGuid()), "payments.create", "abc"));
        Assert.NotEqual(id, PaymentIdentity.For(tenant, "Payments.create", "abc"));
        Assert.NotEqual(id, PaymentIdentity.For(tenant, "payments.create", "ABC"));
        Assert.NotEqual(id, PaymentIdentity.For(tenant, "payments.createa", "bc"));
    }
}
