using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214090000_AddOutboxQuarantine")]
public sealed class AddOutboxQuarantine : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE outbox
                ADD COLUMN attempts integer NOT NULL DEFAULT 0 CHECK (attempts >= 0),
                ADD COLUMN next_attempt_at timestamptz NOT NULL DEFAULT now(),
                ADD COLUMN last_error_type text CHECK (char_length(last_error_type) BETWEEN 1 AND 128),
                ADD COLUMN dead_at timestamptz,
                ADD CONSTRAINT ck_outbox_error CHECK ((attempts = 0) = (last_error_type IS NULL)),
                ADD CONSTRAINT ck_outbox_dead CHECK (dead_at IS NULL OR (attempts > 0 AND dispatched_at IS NULL));

            CREATE INDEX ix_outbox_due ON outbox (tenant_id, next_attempt_at, created_at, event_id)
                WHERE dispatched_at IS NULL AND dead_at IS NULL;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Use a forward migration to preserve outbox quarantine history.");
}
