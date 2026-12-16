using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Triway.Pay.Modules.Identity.Domain;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class ApiCredentialMigrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task LastUseMigrationCanRollBackBeforeAnyAuditHistory()
    {
        var connection = await fixture.CreateEmptyDatabaseConnectionStringAsync();
        var options = new DbContextOptionsBuilder<PaymentsDbContext>().UseNpgsql(connection).Options;
        await using var db = new PaymentsDbContext(options);
        Task<bool> HasNullableColumn() => db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema()
                AND table_name = 'api_clients' AND column_name = 'last_used_at' AND is_nullable = 'YES') AS "Value"
            """).SingleAsync();
        await db.Database.MigrateAsync();
        Assert.True(await HasNullableColumn());
        await db.GetService<IMigrator>().MigrateAsync("20261215040000_AddProviderEvents");
        Assert.False(await HasNullableColumn());
        await db.Database.MigrateAsync();
        Assert.True(await HasNullableColumn());
    }

    [Fact]
    public async Task UpgradeEnforcesGlobalClientIdHashSizeAndExistingTenant()
    {
        var connection = await fixture.CreateEmptyDatabaseConnectionStringAsync();
        var options = new DbContextOptionsBuilder<PaymentsDbContext>().UseNpgsql(connection).Options;
        await using var db = new PaymentsDbContext(options);
        await db.GetService<IMigrator>().MigrateAsync("20261214050000_AddRequestedRefundsIndex");
        var a = new TenantId(Guid.NewGuid());
        var b = new TenantId(Guid.NewGuid());
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, status, plan)
            VALUES ({a.Value}, 'Active', 'test'), ({b.Value}, 'Active', 'test')
            """);
        await db.Database.MigrateAsync();

        var store = new ApiCredentialStore(options, new Triway.Pay.Modules.Audit.DevelopmentCommitmentKey());
        var id = Guid.NewGuid();
        Task Insert(TenantId tenant, Guid clientId, int size) => store.InsertAsync(
            new ApiClient(tenant, clientId, clientId.ToString("N"), [Scopes.PaymentsRead]),
            RandomNumberGenerator.GetBytes(size), DateTimeOffset.UtcNow, default);

        await Insert(a, id, 32);
        var duplicate = await Assert.ThrowsAsync<PostgresException>(() => Insert(b, id, 32));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicate.SqlState);
        var invalid = await Assert.ThrowsAsync<PostgresException>(() => Insert(b, Guid.NewGuid(), 31));
        Assert.Equal(PostgresErrorCodes.CheckViolation, invalid.SqlState);
        var missing = await Assert.ThrowsAsync<PostgresException>(() => Insert(new(Guid.NewGuid()), Guid.NewGuid(), 32));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, missing.SqlState);
    }
}
