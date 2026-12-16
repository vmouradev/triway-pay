using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214100000_AddWebhookDeliveryLease")]
public sealed class AddWebhookDeliveryLease : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE webhook_deliveries
                ADD COLUMN locked_until timestamptz NULL,
                ADD COLUMN locked_by uuid NULL,
                ADD CONSTRAINT ck_webhook_delivery_lease CHECK (
                    (locked_until IS NULL AND locked_by IS NULL) OR
                    (state = 'Pending' AND locked_until IS NOT NULL AND locked_by IS NOT NULL)
                );
            """);

    // Stop workers and drain active leases before rollback.
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE webhook_deliveries
                DROP CONSTRAINT ck_webhook_delivery_lease,
                DROP COLUMN locked_until,
                DROP COLUMN locked_by;
            """);
}
