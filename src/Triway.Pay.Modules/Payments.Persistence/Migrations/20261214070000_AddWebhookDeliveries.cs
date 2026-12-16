using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214070000_AddWebhookDeliveries")]
public sealed class AddWebhookDeliveries : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE webhook_deliveries (
                tenant_id uuid NOT NULL REFERENCES tenants(id),
                id uuid NOT NULL,
                event_id varchar(128) COLLATE "C" NOT NULL CHECK (event_id ~ '^[A-Za-z0-9_-]+$'),
                destination_url text COLLATE "C" NOT NULL CHECK (destination_url <> '' AND octet_length(destination_url) <= 2048),
                body bytea NOT NULL CHECK (octet_length(body) <= 262144),
                state text NOT NULL,
                attempts integer NOT NULL CHECK (attempts >= 0),
                next_attempt_at timestamptz,
                last_result text,
                created_at timestamptz NOT NULL,
                updated_at timestamptz NOT NULL,
                PRIMARY KEY (tenant_id, id),
                UNIQUE (tenant_id, event_id, destination_url),
                CHECK (updated_at >= created_at AND next_attempt_at >= updated_at),
                CHECK ((state = 'Pending') = (next_attempt_at IS NOT NULL)),
                CHECK ((attempts = 0 AND state = 'Pending' AND last_result IS NULL)
                    OR (attempts > 0 AND last_result IS NOT NULL AND (
                        (state IN ('Pending', 'Exhausted') AND last_result = 'RetryableFailure')
                        OR (state = 'Delivered' AND last_result = 'Delivered')
                        OR (state = 'Failed' AND last_result IN ('Blocked', 'PermanentFailure')))))
            );
            CREATE INDEX ix_webhook_deliveries_due ON webhook_deliveries (tenant_id, next_attempt_at, id)
                WHERE state = 'Pending';
            """);

    // Once deliveries exist, use a forward migration to preserve deduplication and pending work.
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE webhook_deliveries;");
}
