using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214120000_AddWebhookDeliveryEndpoint")]
public sealed class AddWebhookDeliveryEndpoint : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE webhook_deliveries
                ADD COLUMN endpoint_id uuid NULL,
                ADD CONSTRAINT fk_webhook_deliveries_endpoint
                    FOREIGN KEY (tenant_id, endpoint_id) REFERENCES webhook_endpoints (tenant_id, id);
            -- Idempotencia passa a ser por endpoint: dois endpoints do mesmo tenant com a mesma URL
            -- recebem uma entrega cada. NULLS NOT DISTINCT mantem as linhas legadas (sem endpoint) idempotentes.
            ALTER TABLE webhook_deliveries
                DROP CONSTRAINT webhook_deliveries_tenant_id_event_id_destination_url_key;
            CREATE UNIQUE INDEX ux_webhook_deliveries_event_url_endpoint
                ON webhook_deliveries (tenant_id, event_id, destination_url, endpoint_id) NULLS NOT DISTINCT;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP INDEX ux_webhook_deliveries_event_url_endpoint;
            ALTER TABLE webhook_deliveries DROP COLUMN endpoint_id;
            ALTER TABLE webhook_deliveries ADD UNIQUE (tenant_id, event_id, destination_url);
            """);
}
