using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261216010000_AddReconciliationAdjustments")]
public sealed class AddReconciliationAdjustments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        // Nao use chaves no SQL abaixo: o script idempotente do EF passa o texto por string.Format.
        // O indice unico de linha impede ajustar duas vezes a mesma linha reapresentada em outro extrato
        // (criterio: tenant, provedor, referencia, moeda e valor da linha no extrato).
        migrationBuilder.Sql("""
            CREATE TABLE reconciliation_adjustments (
                tenant_id uuid NOT NULL,
                case_id uuid NOT NULL,
                journal_id uuid NOT NULL,
                provider varchar(64) NOT NULL,
                reference varchar(64) COLLATE "C" NOT NULL,
                currency text COLLATE "C" NOT NULL CHECK (length(currency) = 3 AND currency ~ '^[A-Z]+$'),
                line_amount_minor bigint NOT NULL,
                amount_minor bigint NOT NULL CHECK (amount_minor <> 0),
                PRIMARY KEY (tenant_id, case_id),
                UNIQUE (tenant_id, journal_id),
                CONSTRAINT ux_reconciliation_adjustments_line
                    UNIQUE (tenant_id, provider, reference, currency, line_amount_minor),
                FOREIGN KEY (tenant_id, case_id) REFERENCES review_cases (tenant_id, id),
                FOREIGN KEY (tenant_id, journal_id) REFERENCES journals (tenant_id, id)
            );
            CREATE TRIGGER reconciliation_adjustments_immutable
                BEFORE UPDATE OR DELETE OR TRUNCATE ON reconciliation_adjustments
                FOR EACH STATEMENT EXECUTE FUNCTION audit_reject_mutation();

            -- Conta de contrapartida do ajuste, para as moedas que o razao de cada tenant ja usa.
            INSERT INTO ledger_accounts (tenant_id, id, currency, account_type)
            SELECT tenant_id, 'ReconciliationAdjustment', currency, 'Revenue'
            FROM ledger_accounts WHERE id = 'PspReceivable'
            ON CONFLICT (tenant_id, id) DO NOTHING;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            LOCK TABLE reconciliation_adjustments IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM reconciliation_adjustments) THEN
                    RAISE EXCEPTION 'Preserve reconciliation adjustments. Apply a forward fix.';
                END IF;
            END $$;
            DROP TABLE reconciliation_adjustments;
            """);
}
