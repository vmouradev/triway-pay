using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261217010000_AddReconciliationCandidates")]
public sealed class AddReconciliationCandidates : Migration
{
    // Candidates make every discrepancy kind reachable and cases without a statement line possible (ADR 031).
    // The two inline checks are dropped by definition, not by guessed name; the replacements are named.
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DO $$
            DECLARE found record;
            BEGIN
                FOR found IN
                    SELECT conrelid::regclass AS table_name, conname FROM pg_constraint
                    WHERE contype = 'c' AND (
                        (conrelid = 'review_cases'::regclass AND pg_get_constraintdef(oid) LIKE '%kind%') OR
                        (conrelid = 'statement_imports'::regclass AND pg_get_constraintdef(oid) LIKE '%case_count%'))
                LOOP
                    EXECUTE format('ALTER TABLE %s DROP CONSTRAINT %I', found.table_name, found.conname);
                END LOOP;
            END $$;

            ALTER TABLE review_cases ADD CONSTRAINT ck_review_cases_kind CHECK (kind IN
                ('LinhaSemCandidato', 'DuplicadaNoExtrato', 'CandidatoSemLinha', 'ValorDivergente',
                 'MoedaDivergente', 'Ambiguo'));
            ALTER TABLE statement_imports ADD CONSTRAINT ck_statement_imports_case_count
                CHECK (case_count BETWEEN 0 AND 20000);

            CREATE TABLE review_case_candidates (
                tenant_id uuid NOT NULL,
                case_id uuid NOT NULL,
                position integer NOT NULL CHECK (position >= 0),
                currency text COLLATE "C" NOT NULL CHECK (length(currency) = 3 AND currency ~ '^[A-Z]+$'),
                amount_minor bigint NOT NULL CHECK (amount_minor <> 0),
                booked_on date NOT NULL,
                PRIMARY KEY (tenant_id, case_id, position),
                FOREIGN KEY (tenant_id, case_id) REFERENCES review_cases
            );
            CREATE TRIGGER review_case_candidates_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON review_case_candidates
                FOR EACH STATEMENT EXECUTE FUNCTION audit_reject_mutation();
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            LOCK TABLE statement_imports, review_cases, review_case_candidates IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT FROM review_case_candidates) OR EXISTS (SELECT FROM review_cases
                        WHERE kind NOT IN ('LinhaSemCandidato', 'DuplicadaNoExtrato'))
                        OR EXISTS (SELECT FROM statement_imports WHERE case_count > line_count) THEN
                    RAISE EXCEPTION 'Preserve reconciliation candidates. Apply a forward fix.';
                END IF;
            END $$;
            DROP TABLE review_case_candidates;
            ALTER TABLE review_cases DROP CONSTRAINT ck_review_cases_kind;
            ALTER TABLE statement_imports DROP CONSTRAINT ck_statement_imports_case_count;
            ALTER TABLE review_cases ADD CONSTRAINT review_cases_kind_check
                CHECK (kind IN ('LinhaSemCandidato', 'DuplicadaNoExtrato'));
            ALTER TABLE statement_imports ADD CONSTRAINT statement_imports_case_count_check
                CHECK (case_count BETWEEN 0 AND line_count);
            """);
}
