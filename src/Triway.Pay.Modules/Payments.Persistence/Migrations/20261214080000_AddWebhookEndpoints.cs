using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214080000_AddWebhookEndpoints")]
public sealed class AddWebhookEndpoints : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE webhook_endpoints (
                tenant_id uuid NOT NULL REFERENCES tenants(id),
                id uuid NOT NULL,
                url text COLLATE "C" NOT NULL CHECK (octet_length(url) BETWEEN 1 AND 2048 AND btrim(url) <> ''),
                event_types text[] COLLATE "C" NOT NULL CHECK (
                    array_ndims(event_types) = 1 AND cardinality(event_types) BETWEEN 1 AND 20
                    AND array_position(event_types, NULL) IS NULL),
                enabled boolean NOT NULL,
                created_at timestamptz NOT NULL,
                PRIMARY KEY (tenant_id, id)
            );
            CREATE INDEX ix_webhook_endpoints_enabled ON webhook_endpoints (tenant_id, enabled);
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE webhook_endpoints;");
}
