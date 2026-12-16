using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261215050000_AddApiClientLastUsed")]
public sealed class AddApiClientLastUsed : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE api_clients ADD COLUMN IF NOT EXISTS last_used_at timestamptz NULL;

            CREATE TABLE api_client_audit (
                event_id uuid PRIMARY KEY REFERENCES audit_log_events(event_id),
                tenant_id uuid NOT NULL,
                client_id uuid NOT NULL,
                kind text NOT NULL CHECK (kind IN ('ApiClientIssued', 'ApiClientRotated', 'ApiClientRevoked')),
                occurred_at timestamptz NOT NULL,
                actor_id uuid,
                new_client_id uuid,
                grace_ticks bigint,
                CHECK ((kind = 'ApiClientRotated') = (new_client_id IS NOT NULL)),
                CHECK ((kind = 'ApiClientRotated') = (grace_ticks IS NOT NULL))
            );
            CREATE INDEX ix_api_client_audit_tenant_client ON api_client_audit (tenant_id, client_id);
            CREATE TRIGGER api_client_audit_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON api_client_audit
                FOR EACH STATEMENT EXECUTE FUNCTION audit_reject_mutation();
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            LOCK TABLE api_client_audit IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM api_client_audit) THEN
                    RAISE EXCEPTION 'Cannot discard credential audit history';
                END IF;
            END $$;
            DROP TABLE api_client_audit;
            ALTER TABLE api_clients DROP COLUMN IF EXISTS last_used_at;
            """);
}
