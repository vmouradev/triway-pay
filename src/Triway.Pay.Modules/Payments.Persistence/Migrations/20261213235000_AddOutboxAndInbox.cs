using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261213235000_AddOutboxAndInbox")]
public sealed class AddOutboxAndInbox : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE outbox (
                event_id uuid PRIMARY KEY,
                tenant_id uuid NOT NULL REFERENCES tenants (id) ON DELETE RESTRICT,
                type text NOT NULL,
                version integer NOT NULL CHECK (version > 0),
                aggregate_id uuid NOT NULL,
                aggregate_version bigint NOT NULL CHECK (aggregate_version >= 0),
                correlation_id text,
                causation_id text,
                payload jsonb NOT NULL,
                created_at timestamptz NOT NULL,
                dispatched_at timestamptz
            );

            CREATE INDEX ix_outbox_pending ON outbox (tenant_id, created_at, event_id)
                WHERE dispatched_at IS NULL;

            CREATE TABLE inbox (
                consumer text NOT NULL,
                event_id uuid NOT NULL,
                processed_at timestamptz NOT NULL,
                PRIMARY KEY (consumer, event_id)
            );
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "inbox");
        migrationBuilder.DropTable(name: "outbox");
    }
}
