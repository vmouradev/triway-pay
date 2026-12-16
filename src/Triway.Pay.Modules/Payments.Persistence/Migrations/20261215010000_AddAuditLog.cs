using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261215010000_AddAuditLog")]
public sealed class AddAuditLog : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE audit_tenant_sequence (
                log_id varchar(256) COLLATE "C" NOT NULL CHECK (log_id ~ '^[A-Za-z0-9._:-]+$'),
                tenant text COLLATE "C" NOT NULL CHECK (length(tenant) = 64 AND tenant ~ '^[0-9a-f]+$'),
                last_seq bigint NOT NULL CHECK (last_seq BETWEEN 1 AND 9007199254740991),
                PRIMARY KEY (log_id, tenant)
            );

            CREATE TABLE audit_log_events (
                log_id varchar(256) COLLATE "C" NOT NULL,
                tenant text COLLATE "C" NOT NULL,
                seq bigint NOT NULL CHECK (seq BETWEEN 1 AND 9007199254740991),
                event_id uuid PRIMARY KEY CHECK (event_id <> '00000000-0000-0000-0000-000000000000'),
                canonical_bytes bytea NOT NULL CHECK (octet_length(canonical_bytes) BETWEEN 1 AND 8192),
                leaf_hash bytea NOT NULL CHECK (octet_length(leaf_hash) = 32),
                leaf_index integer NOT NULL CHECK (leaf_index BETWEEN 0 AND 2147483646),
                created_at timestamptz NOT NULL DEFAULT statement_timestamp(),
                FOREIGN KEY (log_id, tenant) REFERENCES audit_tenant_sequence(log_id, tenant),
                UNIQUE (log_id, tenant, seq),
                UNIQUE (log_id, leaf_index)
            );

            CREATE TABLE audit_checkpoints (
                log_id varchar(256) COLLATE "C" NOT NULL CHECK (log_id ~ '^[A-Za-z0-9._:-]+$'),
                size integer NOT NULL CHECK (size > 0),
                root bytea NOT NULL CHECK (octet_length(root) = 32),
                signed_at timestamptz NOT NULL,
                key_id varchar(256) NOT NULL CHECK (key_id <> ''),
                algorithm text NOT NULL CHECK (algorithm = 'ECDSA-P256-SHA256-P1363'),
                format_version integer NOT NULL CHECK (format_version = 1),
                signature bytea NOT NULL CHECK (octet_length(signature) = 64),
                consistency_proof bytea CHECK (octet_length(consistency_proof) BETWEEN 1 AND 8192),
                PRIMARY KEY (log_id, size)
            );

            CREATE FUNCTION audit_reject_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Audit history is append-only';
            END $$;
            CREATE TRIGGER audit_events_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON audit_log_events
                FOR EACH STATEMENT EXECUTE FUNCTION audit_reject_mutation();
            CREATE TRIGGER audit_checkpoints_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON audit_checkpoints
                FOR EACH STATEMENT EXECUTE FUNCTION audit_reject_mutation();
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            LOCK TABLE audit_log_events, audit_checkpoints, audit_tenant_sequence IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT FROM audit_log_events) OR EXISTS (SELECT FROM audit_checkpoints)
                    OR EXISTS (SELECT FROM audit_tenant_sequence) THEN
                    RAISE EXCEPTION 'Preserve audit history. Apply a forward fix.';
                END IF;
            END $$;
            DROP TABLE audit_log_events, audit_checkpoints, audit_tenant_sequence;
            DROP FUNCTION audit_reject_mutation();
            """);
}
