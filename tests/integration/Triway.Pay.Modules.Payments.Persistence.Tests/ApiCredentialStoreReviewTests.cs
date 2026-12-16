using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

// Achado 2 da revisão independente (agy) do B05p: a inserção não pode descartar RevokedAt em silêncio.
public sealed class ApiCredentialStoreReviewTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task InsertRejectsAnAlreadyRevokedClientInsteadOfDroppingTheRevocation()
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        var tenant = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO tenants (id, status, plan) VALUES ({tenant}, 'Active', 'test')");
        var now = DateTimeOffset.UtcNow;
        var client = new ApiClient(new(tenant), Guid.NewGuid(), "ref", [Scopes.PaymentsRead], now.AddMinutes(-1));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            new ApiCredentialStore(fixture.Options, new Triway.Pay.Modules.Audit.DevelopmentCommitmentKey()).InsertAsync(client, new byte[32], now, default));

        Assert.Equal(0, await db.Database.SqlQuery<int>(
            $"""SELECT count(*)::int AS "Value" FROM api_clients WHERE tenant_id = {tenant}""").SingleAsync());
    }
}
