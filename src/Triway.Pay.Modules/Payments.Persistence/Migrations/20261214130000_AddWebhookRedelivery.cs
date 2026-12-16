using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214130000_AddWebhookRedelivery")]
public sealed class AddWebhookRedelivery : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE webhook_deliveries
                ADD COLUMN redelivery_count int NOT NULL DEFAULT 0 CHECK (redelivery_count BETWEEN 0 AND 10),
                ADD COLUMN last_redelivery_at timestamptz NULL;
            CREATE INDEX ix_webhook_deliveries_endpoint_page
                ON webhook_deliveries (tenant_id, endpoint_id, created_at DESC, id DESC);
            """);

    // Only before the first manual redelivery. Afterwards forward-fix to retain counts and timestamps.
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP INDEX ix_webhook_deliveries_endpoint_page;
            ALTER TABLE webhook_deliveries DROP COLUMN last_redelivery_at, DROP COLUMN redelivery_count;
            """);
}
