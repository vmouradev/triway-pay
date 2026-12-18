using Microsoft.EntityFrameworkCore;
using Npgsql;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class PoolExhaustionRecoveryTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task ReadsRecoverAfterThePoolWasExhaustedAndTimedOut()
    {
        var connection = new NpgsqlConnectionStringBuilder(
            (await ConnectionStringAsync())) { MaxPoolSize = 3, MinPoolSize = 3, Timeout = 1, MaxAutoPrepare = 64, NoResetOnClose = true }.ConnectionString;
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(connection, postgres => postgres.SetPostgresVersion(17, 0)).Options;
        var store = new PaymentListStore(options);
        var tenant = new TenantId(Guid.NewGuid());

        var holders = Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var held = new NpgsqlConnection(connection);
            await held.OpenAsync();
            await using var sleep = new NpgsqlCommand("SELECT pg_sleep(4)", held);
            await sleep.ExecuteNonQueryAsync();
        }).ToArray();
        await Task.Delay(500);

        var storm = await Task.WhenAll(Enumerable.Range(0, 40).Select(async _ =>
        {
            try { await store.ListAsync(tenant, null, null, 5, CancellationToken.None); return true; }
            catch (Exception) { return false; }
        }));
        await Task.WhenAll(holders);

        Assert.Contains(false, storm);
        for (var attempt = 0; attempt < 20; attempt++)
            Assert.Empty(await store.ListAsync(tenant, null, null, 5, CancellationToken.None));
    }

    [Fact]
    public async Task ReadsRecoverAfterManyCallsWereCancelledWhileOpeningConnections()
    {
        var connection = new NpgsqlConnectionStringBuilder(
            (await ConnectionStringAsync())) { MaxPoolSize = 3, MinPoolSize = 3, Timeout = 2, MaxAutoPrepare = 64, NoResetOnClose = true }.ConnectionString;
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(connection, postgres => postgres.SetPostgresVersion(17, 0)).Options;
        var store = new PaymentListStore(options);
        var tenant = new TenantId(Guid.NewGuid());

        await Task.WhenAll(Enumerable.Range(0, 3000).Select(async i =>
        {
            await Task.Yield();
            using var cancel = new CancellationTokenSource();
            cancel.CancelAfter(TimeSpan.FromMicroseconds(100 + i % 40 * 50));
            try { await store.ListAsync(tenant, null, null, 5, cancel.Token); }
            catch (Exception) { }
        }));

        for (var attempt = 0; attempt < 20; attempt++)
            Assert.Empty(await store.ListAsync(tenant, null, null, 5, CancellationToken.None));
    }

    private async Task<string> ConnectionStringAsync()
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        return db.Database.GetConnectionString()!;
    }

    [Fact]
    public async Task ReadsRecoverWhenWaitersAreCancelledWhileConnectionsAreHandedOver()
    {
        var connection = new NpgsqlConnectionStringBuilder(
            (await ConnectionStringAsync())) { MaxPoolSize = 3, MinPoolSize = 3, Timeout = 30, MaxAutoPrepare = 64, NoResetOnClose = true }.ConnectionString;
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(connection, postgres => postgres.SetPostgresVersion(17, 0)).Options;
        var store = new PaymentListStore(options);
        var tenant = new TenantId(Guid.NewGuid());

        for (var round = 0; round < 6; round++)
        {
            var holders = Enumerable.Range(0, 3).Select(async _ =>
            {
                await using var held = new NpgsqlConnection(connection);
                await held.OpenAsync();
                await using var sleep = new NpgsqlCommand("SELECT pg_sleep(1)", held);
                await sleep.ExecuteNonQueryAsync();
            }).ToArray();
            await Task.Delay(100);

            await Task.WhenAll(Enumerable.Range(0, 400).Select(async i =>
            {
                await Task.Yield();
                using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(900 + i % 40 * 5));
                try { await store.ListAsync(tenant, null, null, 5, cancel.Token); }
                catch (Exception) { }
            }));
            await Task.WhenAll(holders);
        }

        using var final = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        for (var attempt = 0; attempt < 10; attempt++)
            Assert.Empty(await store.ListAsync(tenant, null, null, 5, final.Token));
    }
}
