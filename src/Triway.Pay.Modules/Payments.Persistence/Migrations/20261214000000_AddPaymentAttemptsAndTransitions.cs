using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214000000_AddPaymentAttemptsAndTransitions")]
public sealed class AddPaymentAttemptsAndTransitions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE payment_attempts (
                tenant_id uuid NOT NULL,
                id uuid NOT NULL,
                payment_id uuid NOT NULL,
                provider_account_id uuid NOT NULL,
                provider_ref text,
                state text NOT NULL CHECK (state IN ('Processing', 'Unknown', 'Pending', 'Authorized', 'Captured', 'Declined')),
                operation_key text NOT NULL,
                created_at timestamptz NOT NULL,
                updated_at timestamptz NOT NULL,
                PRIMARY KEY (tenant_id, id),
                UNIQUE (tenant_id, provider_account_id, operation_key),
                FOREIGN KEY (tenant_id, payment_id) REFERENCES payments (tenant_id, id) ON DELETE RESTRICT
            );

            CREATE UNIQUE INDEX ux_payment_attempts_open ON payment_attempts (tenant_id, payment_id)
                WHERE state IN ('Processing', 'Unknown', 'Pending', 'Authorized');

            CREATE INDEX ix_payment_attempts_stuck ON payment_attempts (tenant_id, created_at, id)
                WHERE state = 'Processing';

            CREATE TABLE payment_transitions (
                tenant_id uuid NOT NULL,
                payment_id uuid NOT NULL,
                version bigint NOT NULL CHECK (version > 0),
                "from" text NOT NULL,
                "to" text NOT NULL,
                source text NOT NULL,
                reason text NOT NULL,
                occurred_at timestamptz NOT NULL,
                event_id uuid NOT NULL UNIQUE,
                PRIMARY KEY (tenant_id, payment_id, version),
                FOREIGN KEY (tenant_id, payment_id) REFERENCES payments (tenant_id, id) ON DELETE RESTRICT
            );
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "payment_transitions");
        migrationBuilder.DropTable(name: "payment_attempts");
    }
}
