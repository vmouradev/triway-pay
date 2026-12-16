using Microsoft.EntityFrameworkCore;
using Npgsql;
using Triway.Pay.Modules.Identity.Application;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Persistence;

namespace Triway.Pay.EndToEnd.Tests;

public sealed class UserDirectoryTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Theory]
    [InlineData("Disabled")]
    [InlineData("Suspended")]
    [InlineData("InvalidRole")]
    public async Task InvalidMembershipIsDenied(string scenario)
    {
        var tenant = Guid.NewGuid();
        await new DevelopmentUserSeed(postgres.Options).SeedAsync("test", scenario, tenant, Guid.NewGuid(), default);
        await using var db = new PaymentsDbContext(postgres.Options);
        await db.Database.OpenConnectionAsync();
        var options = new DbContextOptionsBuilder<PaymentsDbContext>().UseNpgsql(db.Database.GetDbConnection()).Options;
        var directory = new UserDirectory(options);
        var auth = new UserAuthenticator(directory);
        Assert.NotNull((await auth.ResolveAsync("test", scenario)).User);
        switch (scenario)
        {
            case "Disabled":
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE user_membership SET status = 'Disabled' WHERE tenant_id = {tenant}");
                break;
            case "Suspended":
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tenants SET status = 'Suspended' WHERE id = {tenant}");
                break;
            case "InvalidRole":
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    CREATE TEMP TABLE user_membership AS SELECT * FROM public.user_membership WHERE tenant_id = {tenant};
                    UPDATE pg_temp.user_membership SET roles = ARRAY['Viewer','Invalid'];
                    """);
                break;
        }
        Assert.Null(await directory.ResolveAsync("test", scenario));
        Assert.Same(UserResolution.Denied, await auth.ResolveAsync("test", scenario));
    }

    [Fact]
    public async Task OnlyExactUniquePairsResolveToTheirStoredTenant()
    {
        var seed = new DevelopmentUserSeed(postgres.Options);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var user = Guid.NewGuid();
        await seed.SeedAsync("one", "same", first, user, default);
        await seed.SeedAsync("two", "same", second, Guid.NewGuid(), default);
        await seed.SeedAsync("one", "same", second, Guid.NewGuid(), default);

        var auth = new UserAuthenticator(new UserDirectory(postgres.Options));
        Assert.Null((await auth.ResolveAsync("unknown", "same")).User);
        Assert.Null((await auth.ResolveAsync("one", "Same")).User);
        Assert.Null((await auth.ResolveAsync("one", "")).User);
        var found = (await auth.ResolveAsync("one", "same")).User;
        Assert.NotNull(found);
        Assert.Equal(first, found.TenantId.Value);
        Assert.Equal(user, found.UserId);
        Assert.Equal(UserRole.Viewer, Assert.Single(found.Roles));
        Assert.Equal(second, (await auth.ResolveAsync("two", "same")).User?.TenantId.Value);

        await using var db = new PaymentsDbContext(postgres.Options);
        var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("""
            INSERT INTO user_membership SELECT * FROM user_membership WHERE issuer = 'one' AND subject = 'same'
            """));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, error.SqlState);
    }
}
