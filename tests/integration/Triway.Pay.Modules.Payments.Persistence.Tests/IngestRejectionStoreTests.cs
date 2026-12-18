using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Persistence;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class IngestRejectionStoreTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task RecordIsIdempotentAndVisibleOnlyToItsOwnTenant()
    {
        var store = new IngestRejectionStore(fixture.Options, TimeProvider.System);
        var tenant = new TenantId(Guid.NewGuid());
        var other = new TenantId(Guid.NewGuid());
        var payment = Guid.NewGuid();
        Assert.False(await store.ContainsAsync(tenant, payment, default));

        await store.RecordAsync(tenant, payment, "processing_failed", default);
        await store.RecordAsync(tenant, payment, "rejected_by_policy", default);

        Assert.True(await store.ContainsAsync(tenant, payment, default));
        Assert.False(await store.ContainsAsync(other, payment, default));
        Assert.False(await store.ContainsAsync(tenant, Guid.NewGuid(), default));
        await Assert.ThrowsAnyAsync<Exception>(() => store.RecordAsync(tenant, Guid.NewGuid(), "other", default));
    }
}
