using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214160000_RestrictWebhookRetirementMode")]
public sealed class RestrictWebhookRetirementMode : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE webhook_endpoint_secrets
                DROP CONSTRAINT ck_webhook_retired_mode,
                ADD CONSTRAINT ck_webhook_retired_mode CHECK (
                    (retired_at IS NULL) = (retired_mode IS NULL)
                    AND retired_mode IN ('Scheduled', 'Immediate')
                );
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE webhook_endpoint_secrets
                DROP CONSTRAINT ck_webhook_retired_mode,
                ADD CONSTRAINT ck_webhook_retired_mode CHECK (
                    (retired_at IS NULL) = (retired_mode IS NULL)
                    AND retired_mode IN ('Scheduled', 'Immediate', 'Expired')
                );
            """);
}
