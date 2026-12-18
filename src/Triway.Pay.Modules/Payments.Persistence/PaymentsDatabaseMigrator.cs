using Microsoft.EntityFrameworkCore;
using Npgsql;
using Triway.Pay.Modules.Payments.Persistence.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence;

public static class PaymentsDatabaseMigrator
{
    public const string OnlineIndexCommand = """
        CREATE INDEX CONCURRENTLY IF NOT EXISTS ix_payment_attempts_stuck_next ON payment_attempts (tenant_id, updated_at, id)
            WHERE state IN ('Processing', 'Unknown', 'Pending', 'Authorized');
        """;

    public static async Task MigrateAsync(PaymentsDbContext db, CancellationToken cancellationToken = default)
    {
        var pending = await db.Database.GetPendingMigrationsAsync(cancellationToken);
        if (pending.Contains(RotateStuckPaymentAttemptsByUpdatedAt.Id, StringComparer.Ordinal))
            await PrepareStuckIndexAsync(db.Database.GetConnectionString()!, cancellationToken);
        await db.Database.MigrateAsync(cancellationToken);
    }

    private static async Task PrepareStuckIndexAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        if (!await ScalarAsync(connection, "SELECT to_regclass('payment_attempts') IS NOT NULL", cancellationToken))
            return;
        if (await ScalarAsync(connection, """
                SELECT EXISTS (SELECT 1 FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid
                               WHERE c.relname = 'ix_payment_attempts_stuck_next' AND NOT i.indisvalid)
                """, cancellationToken))
            await ExecuteAsync(connection, "DROP INDEX CONCURRENTLY IF EXISTS ix_payment_attempts_stuck_next", cancellationToken);
        await ExecuteAsync(connection, OnlineIndexCommand, cancellationToken);
    }

    private static async Task<bool> ScalarAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 0 };
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
