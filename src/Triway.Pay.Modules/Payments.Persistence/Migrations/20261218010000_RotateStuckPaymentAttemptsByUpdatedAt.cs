using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration(Id)]
public sealed class RotateStuckPaymentAttemptsByUpdatedAt : Migration
{
    internal const string Id = "20261218010000_RotateStuckPaymentAttemptsByUpdatedAt";

    protected override void Up(MigrationBuilder migrationBuilder) => Swap(migrationBuilder, "updated_at");

    protected override void Down(MigrationBuilder migrationBuilder) => Swap(migrationBuilder, "created_at");

    private static void Swap(MigrationBuilder migrationBuilder, string column) => migrationBuilder.Sql($"""
        SET LOCAL lock_timeout = '2s';
        CREATE INDEX IF NOT EXISTS ix_payment_attempts_stuck_next ON payment_attempts (tenant_id, {column}, id)
            WHERE state IN ('Processing', 'Unknown', 'Pending', 'Authorized');
        DROP INDEX IF EXISTS ix_payment_attempts_stuck;
        ALTER INDEX ix_payment_attempts_stuck_next RENAME TO ix_payment_attempts_stuck;
        """);
}
