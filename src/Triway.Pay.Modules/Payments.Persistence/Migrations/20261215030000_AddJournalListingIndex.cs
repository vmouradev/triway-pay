using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261215030000_AddJournalListingIndex")]
public sealed class AddJournalListingIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE INDEX ix_journals_tenant_posted_id ON journals (tenant_id, posted_at DESC, id DESC);
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP INDEX ix_journals_tenant_posted_id;
            """);
}
