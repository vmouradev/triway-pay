using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261215020000_AddReconciliation")]
public sealed class AddReconciliation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE statement_imports (
                tenant_id uuid NOT NULL REFERENCES tenants(id),
                fingerprint text COLLATE "C" NOT NULL CHECK (length(fingerprint) = 64 AND fingerprint ~ '^[A-F0-9]+$'),
                provider varchar(64) NOT NULL,
                period_start date NOT NULL,
                period_end date NOT NULL CHECK (period_end >= period_start),
                imported_by uuid NOT NULL,
                imported_at timestamptz NOT NULL DEFAULT statement_timestamp(),
                line_count integer NOT NULL CHECK (line_count BETWEEN 1 AND 10000),
                case_count integer NOT NULL CHECK (case_count BETWEEN 0 AND line_count),
                FOREIGN KEY (tenant_id, imported_by) REFERENCES api_clients,
                PRIMARY KEY (tenant_id, fingerprint)
            );
            CREATE TABLE statement_lines (
                tenant_id uuid NOT NULL,
                fingerprint text COLLATE "C" NOT NULL,
                line integer NOT NULL CHECK (line BETWEEN 2 AND 10001),
                reference varchar(64) COLLATE "C" NOT NULL,
                booked_on date NOT NULL,
                currency text COLLATE "C" NOT NULL CHECK (length(currency) = 3 AND currency ~ '^[A-Z]+$'),
                amount_minor bigint NOT NULL CHECK (amount_minor <> 0),
                total_minor bigint NOT NULL,
                PRIMARY KEY (tenant_id, fingerprint, line),
                FOREIGN KEY (tenant_id, fingerprint) REFERENCES statement_imports
            );
            CREATE INDEX statement_lines_reference ON statement_lines (tenant_id, fingerprint, reference);
            CREATE TABLE review_cases (
                tenant_id uuid NOT NULL,
                id uuid NOT NULL DEFAULT gen_random_uuid(),
                fingerprint text COLLATE "C" NOT NULL,
                reference varchar(64) COLLATE "C" NOT NULL,
                kind text NOT NULL CHECK (kind IN ('LinhaSemCandidato','DuplicadaNoExtrato')),
                PRIMARY KEY (tenant_id, id),
                UNIQUE (tenant_id, fingerprint, reference),
                FOREIGN KEY (tenant_id, fingerprint) REFERENCES statement_imports
            );
            CREATE TABLE review_transitions (
                tenant_id uuid NOT NULL,
                case_id uuid NOT NULL,
                actor uuid NOT NULL,
                recorded_at timestamptz NOT NULL DEFAULT statement_timestamp(),
                prior text NOT NULL,
                state text NOT NULL,
                decision text,
                reason varchar(200),
                amount_minor bigint CHECK (amount_minor <> 0),
                currency text COLLATE "C" CHECK (length(currency) = 3 AND currency ~ '^[A-Z]+$'),
                PRIMARY KEY (tenant_id, case_id, state),
                FOREIGN KEY (tenant_id, case_id) REFERENCES review_cases,
                FOREIGN KEY (tenant_id, actor) REFERENCES api_clients,
                CHECK ((prior = 'Discrepancy' AND state = 'InReview' AND decision IS NULL)
                    OR (prior = 'InReview' AND state = 'Resolved' AND decision IS NOT NULL
                        AND decision IN ('Aprovado','Rejeitado'))),
                CHECK (CASE WHEN decision = 'Aprovado'
                    THEN amount_minor IS NOT NULL AND currency IS NOT NULL AND reason IS NOT NULL AND trim(reason) <> ''
                    ELSE amount_minor IS NULL AND currency IS NULL AND reason IS NULL END)
            );
            CREATE TRIGGER review_history_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON review_transitions
                FOR EACH STATEMENT EXECUTE FUNCTION audit_reject_mutation();
            CREATE TRIGGER statement_imports_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON statement_imports
                FOR EACH STATEMENT EXECUTE FUNCTION audit_reject_mutation();
            CREATE TRIGGER statement_lines_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON statement_lines
                FOR EACH STATEMENT EXECUTE FUNCTION audit_reject_mutation();
            CREATE TRIGGER review_cases_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON review_cases
                FOR EACH STATEMENT EXECUTE FUNCTION audit_reject_mutation();
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            LOCK TABLE statement_imports, statement_lines, review_cases, review_transitions IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT FROM statement_imports) THEN
                    RAISE EXCEPTION 'Preserve reconciliation history. Apply a forward fix.';
                END IF;
            END $$;
            DROP TABLE review_transitions, review_cases, statement_lines, statement_imports;
            """);
}
