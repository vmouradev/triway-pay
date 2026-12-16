using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214150000_AddWebhookSecretRetirementMode")]
public sealed class AddWebhookSecretRetirementMode : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE webhook_endpoint_secrets ADD COLUMN retired_mode text;
            UPDATE webhook_endpoint_secrets SET retired_mode = 'Scheduled' WHERE retired_at IS NOT NULL;
            ALTER TABLE webhook_endpoint_secrets
                DROP CONSTRAINT webhook_endpoint_secrets_check,
                ADD CONSTRAINT ck_webhook_retired_mode CHECK (
                    (retired_at IS NULL) = (retired_mode IS NULL)
                    AND retired_mode IN ('Scheduled', 'Immediate', 'Expired')
                ),
                ADD CONSTRAINT ck_webhook_retired_time CHECK (
                    retired_at >= created_at AND
                    (retired_mode = 'Immediate' OR retired_at >= created_at + interval '24 hours')
                );
            """);

    // Down only before any non-legacy retirement. Preserve audit history by rolling forward otherwise.
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE webhook_endpoint_secrets
                ADD CONSTRAINT ck_webhook_legacy_mode CHECK (retired_mode = 'Scheduled'),
                ADD CONSTRAINT webhook_endpoint_secrets_check CHECK (retired_at >= created_at + interval '24 hours');
            ALTER TABLE webhook_endpoint_secrets DROP COLUMN retired_mode;
            """);
}
