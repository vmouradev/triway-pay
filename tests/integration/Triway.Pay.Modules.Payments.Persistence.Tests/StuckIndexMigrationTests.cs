using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Triway.Pay.Modules.Payments.Persistence;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class StuckIndexMigrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Previous = "20261217010000_AddReconciliationCandidates";

    [Fact]
    public async Task IndexRebuildNeverBlocksWritersAndLeavesOneValidIndex()
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Previous);
        Assert.Contains("created_at", await Definition(), StringComparison.Ordinal);

        var connectionString = db.Database.GetConnectionString()!;
        await using var holder = new NpgsqlConnection(connectionString);
        await holder.OpenAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        await using (var lockTable = new NpgsqlCommand("LOCK TABLE payment_attempts IN ROW EXCLUSIVE MODE", holder, transaction))
            await lockTable.ExecuteNonQueryAsync();

        var rebuild = Task.Run(() => PaymentsDatabaseMigrator.MigrateAsync(db));
        try
        {
            await WaitUntilBuildIsWaiting(connectionString, rebuild);

            await using var writer = new NpgsqlConnection(connectionString);
            await writer.OpenAsync();
            var tenant = Guid.NewGuid();
            var payment = Guid.NewGuid();
            await using var insert = new NpgsqlCommand("""
                INSERT INTO tenants (id, status, plan) VALUES (@tenant, 'Active', 'test');
                INSERT INTO payments (tenant_id, id, amount_minor, currency, state, version) VALUES (@tenant, @payment, 1, 'BRL', 'Processing', 1);
                INSERT INTO payment_attempts (tenant_id, id, payment_id, provider_account_id, state, operation_key, created_at, updated_at)
                VALUES (@tenant, @payment, @payment, @tenant, 'Processing', 'k', now(), now());
                """, writer) { CommandTimeout = 5 };
            insert.Parameters.AddWithValue("tenant", tenant);
            insert.Parameters.AddWithValue("payment", payment);
            await insert.ExecuteNonQueryAsync();
            Assert.False(rebuild.IsCompleted);
        }
        finally
        {
            await transaction.RollbackAsync();
            await rebuild.WaitAsync(TimeSpan.FromSeconds(30));
        }

        Assert.Contains("updated_at", await Definition(), StringComparison.Ordinal);
        Assert.Equal(1L, await Scalar($"SELECT count(*) FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE c.relname = 'ix_payment_attempts_stuck' AND i.indisvalid"));
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM pg_class WHERE relname = 'ix_payment_attempts_stuck_next'"));
    }

    [Fact]
    public async Task InterruptedBuildLeavesAnInvalidIndexThatTheNextRunReplacesWithAValidOne()
    {
        await using var db = new PaymentsDbContext(fixture.Options);
        await db.GetService<IMigrator>().MigrateAsync(Previous);
        var tenant = Guid.NewGuid();
        var payment = Guid.NewGuid();
        await Execute($"""
            INSERT INTO tenants (id, status, plan) VALUES ('{tenant}', 'Active', 'test');
            INSERT INTO payments (tenant_id, id, amount_minor, currency, state, version) VALUES
                ('{tenant}', '{payment}', 1, 'BRL', 'Processing', 1), ('{tenant}', '{tenant}', 1, 'BRL', 'Processing', 1);
            INSERT INTO payment_attempts (tenant_id, id, payment_id, provider_account_id, state, operation_key, created_at, updated_at)
            VALUES ('{tenant}', '{payment}', '{payment}', '{tenant}', 'Processing', 'a', now(), now()),
                   ('{tenant}', '{tenant}', '{tenant}', '{tenant}', 'Processing', 'b', now(), now());
            """);
        await Assert.ThrowsAsync<PostgresException>(() => Execute(
            "CREATE UNIQUE INDEX CONCURRENTLY ix_payment_attempts_stuck_next ON payment_attempts (tenant_id)"));
        Assert.Equal(1L, await Scalar("SELECT count(*) FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE c.relname = 'ix_payment_attempts_stuck_next' AND NOT i.indisvalid"));

        await PaymentsDatabaseMigrator.MigrateAsync(db);

        Assert.Equal(1L, await Scalar("SELECT count(*) FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE c.relname = 'ix_payment_attempts_stuck' AND i.indisvalid AND NOT i.indisunique"));
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM pg_class WHERE relname = 'ix_payment_attempts_stuck_next'"));
    }

    private async Task Execute(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private string ConnectionString() =>
        fixture.Options.FindExtension<Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure.Internal.NpgsqlOptionsExtension>()!.ConnectionString!;

    private static async Task WaitUntilBuildIsWaiting(string connectionString, Task rebuild)
    {
        await using var probe = new NpgsqlConnection(connectionString);
        await probe.OpenAsync();
        for (var attempt = 0; attempt < 100; attempt++)
        {
            await using var command = new NpgsqlCommand("""
                SELECT count(*) FROM pg_stat_activity
                WHERE query LIKE 'CREATE INDEX CONCURRENTLY%' AND wait_event_type IS NOT NULL
                """, probe);
            if ((long)(await command.ExecuteScalarAsync())! > 0)
                return;
            if (rebuild.IsCompleted)
                await rebuild;
            await Task.Delay(100);
        }

        throw new TimeoutException("The concurrent index build never started waiting.");
    }

    private async Task<string> Definition() =>
        (string)(await ScalarObject("SELECT indexdef FROM pg_indexes WHERE indexname = 'ix_payment_attempts_stuck'"))!;

    private async Task<long> Scalar(string sql) => (long)(await ScalarObject(sql))!;

    private async Task<object?> ScalarObject(string sql)
    {
        await using var connection = new NpgsqlConnection(fixture.Options.FindExtension<Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure.Internal.NpgsqlOptionsExtension>()!.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }
}
