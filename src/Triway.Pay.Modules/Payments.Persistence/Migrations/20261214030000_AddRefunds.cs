using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214030000_AddRefunds")]
public sealed class AddRefunds : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE refunds (
                tenant_id uuid NOT NULL,
                id uuid NOT NULL,
                payment_id uuid NOT NULL,
                amount_minor bigint NOT NULL CHECK (amount_minor > 0),
                currency varchar(3) NOT NULL,
                state text NOT NULL CHECK (state IN ('Requested', 'Processing', 'Pending', 'Confirmed', 'Failed', 'Unknown')),
                provider_account_id uuid NOT NULL,
                capture_ref text NOT NULL CHECK (btrim(capture_ref) <> ''),
                provider_ref text,
                operation_key text NOT NULL,
                version bigint NOT NULL CHECK (version >= 0),
                created_at timestamptz NOT NULL,
                updated_at timestamptz NOT NULL,
                PRIMARY KEY (tenant_id, id),
                UNIQUE (tenant_id, provider_account_id, operation_key),
                FOREIGN KEY (tenant_id, payment_id) REFERENCES payments (tenant_id, id) ON DELETE RESTRICT
            );

            CREATE INDEX ix_refunds_payment ON refunds (tenant_id, payment_id, state);

            CREATE INDEX ix_refunds_stuck ON refunds (tenant_id, updated_at, id)
                WHERE state IN ('Processing', 'Unknown', 'Pending');

            CREATE TABLE refund_transitions (
                tenant_id uuid NOT NULL,
                refund_id uuid NOT NULL,
                version bigint NOT NULL CHECK (version >= 0),
                "from" text,
                "to" text NOT NULL,
                source text NOT NULL,
                reason text NOT NULL,
                occurred_at timestamptz NOT NULL,
                event_id uuid NOT NULL UNIQUE,
                PRIMARY KEY (tenant_id, refund_id, version),
                FOREIGN KEY (tenant_id, refund_id) REFERENCES refunds (tenant_id, id) ON DELETE RESTRICT,
                CHECK ((version = 0 AND "from" IS NULL AND "to" = 'Requested') OR (version > 0 AND "from" IS NOT NULL))
            );

            CREATE TABLE refund_idempotency_records (
                tenant_id uuid NOT NULL,
                operation text NOT NULL CHECK (operation = 'refunds.create'),
                key_digest bytea NOT NULL,
                request_digest bytea NOT NULL,
                response_ref uuid NOT NULL,
                expires_at timestamptz NOT NULL,
                PRIMARY KEY (tenant_id, operation, key_digest),
                FOREIGN KEY (tenant_id, response_ref) REFERENCES refunds (tenant_id, id) ON DELETE RESTRICT
                    DEFERRABLE INITIALLY DEFERRED
            );
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE refund_idempotency_records, refunds IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM refunds) THEN
                    RAISE EXCEPTION 'Refund history exists. Preserve it and apply a forward fix.';
                END IF;
            END;
            $$;
            """);
        migrationBuilder.DropTable("refund_idempotency_records");
        migrationBuilder.DropTable("refund_transitions");
        migrationBuilder.DropTable("refunds");
    }
}
