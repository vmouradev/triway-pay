using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261218020000_AddIngestRejections")]
public sealed class AddIngestRejections : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE payment_ingest_rejections (
                tenant_id uuid NOT NULL,
                payment_id uuid NOT NULL,
                reason text NOT NULL CHECK (reason IN ('rejected_by_policy', 'processing_failed')),
                rejected_at timestamptz NOT NULL,
                PRIMARY KEY (tenant_id, payment_id)
            );
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE payment_ingest_rejections;");
}
