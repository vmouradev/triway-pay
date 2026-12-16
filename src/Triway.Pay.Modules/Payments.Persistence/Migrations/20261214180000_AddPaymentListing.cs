using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214180000_AddPaymentListing")]
public sealed class AddPaymentListing : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE payments ADD COLUMN created_at timestamptz NOT NULL DEFAULT statement_timestamp();

            UPDATE payments p SET created_at = events.created_at
            FROM (
                SELECT tenant_id, aggregate_id, min(created_at) AS created_at
                FROM outbox WHERE type = 'PaymentCreated'
                GROUP BY tenant_id, aggregate_id
            ) events
            WHERE p.tenant_id = events.tenant_id AND p.id = events.aggregate_id;

            CREATE INDEX ix_payments_tenant_created_id ON payments (tenant_id, created_at DESC, id DESC);
            CREATE INDEX ix_payments_tenant_state_created_id ON payments (tenant_id, state, created_at DESC, id DESC);
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP INDEX ix_payments_tenant_state_created_id;
            DROP INDEX ix_payments_tenant_created_id;
            ALTER TABLE payments DROP COLUMN created_at;
            """);
}
