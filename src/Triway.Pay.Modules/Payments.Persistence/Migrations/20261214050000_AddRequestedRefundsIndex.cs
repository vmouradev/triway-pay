using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214050000_AddRequestedRefundsIndex")]
public sealed class AddRequestedRefundsIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Fila de despacho: mesma ordem de ListRequestedRefundIdsAsync (updated_at, id). Sem chaves {} no SQL.
        migrationBuilder.Sql("""
            CREATE INDEX ix_refunds_requested ON refunds (tenant_id, updated_at, id)
                WHERE state = 'Requested';
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP INDEX ix_refunds_requested;");
}
