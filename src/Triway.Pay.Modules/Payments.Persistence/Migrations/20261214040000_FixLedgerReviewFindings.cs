using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214040000_FixLedgerReviewFindings")]
public sealed class FixLedgerReviewFindings : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Não use chaves no SQL abaixo: o script idempotente do EF passa o texto por string.Format.
        // Um journal só pode ser revertido uma vez (correção compensatória única).
        migrationBuilder.Sql("""
            CREATE UNIQUE INDEX ux_journals_single_reversal
                ON journals (tenant_id, reverses_journal_id)
                WHERE reverses_journal_id IS NOT NULL;

            -- O backfill do AddLedger gravava causation_id sem hífens; normaliza para o formato D dos demais eventos.
            UPDATE outbox SET causation_id = causation_id::uuid::text
            WHERE length(causation_id) = 32 AND causation_id !~ '[^0-9a-f]';
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // A normalização do causation_id não é revertida (o formato D é o canônico).
        migrationBuilder.Sql("DROP INDEX ux_journals_single_reversal;");
    }
}
