using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214140000_AddOutboxReplays")]
public sealed class AddOutboxReplays : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE INDEX ix_outbox_dead ON outbox (tenant_id, dead_at DESC, event_id)
                WHERE dead_at IS NOT NULL;

            CREATE TABLE outbox_replays (
                id uuid PRIMARY KEY,
                tenant_id uuid NOT NULL REFERENCES tenants(id),
                event_id uuid NOT NULL REFERENCES outbox(event_id),
                operator_client_id uuid NOT NULL,
                operator_tenant_id uuid NOT NULL,
                reason text NOT NULL CHECK (char_length(reason) BETWEEN 1 AND 200),
                replayed_at timestamptz NOT NULL DEFAULT clock_timestamp(),
                FOREIGN KEY (operator_tenant_id, operator_client_id) REFERENCES api_clients(tenant_id, client_id)
            );

            CREATE INDEX ix_outbox_replays_event ON outbox_replays (tenant_id, event_id);
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Use a forward migration to preserve the replay audit trail.");
}
