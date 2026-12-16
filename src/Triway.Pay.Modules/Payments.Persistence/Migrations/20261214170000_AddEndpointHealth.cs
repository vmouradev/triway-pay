using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214170000_AddEndpointHealth")]
public sealed class AddEndpointHealth : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE webhook_endpoints
                ADD COLUMN failure_streak_started_at timestamptz NULL,
                ADD COLUMN failure_streak_count int NOT NULL DEFAULT 0,
                ADD COLUMN disabled_at timestamptz NULL,
                ADD COLUMN disabled_reason text NULL;

            -- Legacy inactive endpoints have no recorded cause. Mark the observation time.
            UPDATE webhook_endpoints SET disabled_at = statement_timestamp() WHERE NOT enabled;

            ALTER TABLE webhook_endpoints
                ADD CONSTRAINT ck_endpoint_streak CHECK (
                    failure_streak_count >= 0 AND
                    (failure_streak_count = 0) = (failure_streak_started_at IS NULL)),
                ADD CONSTRAINT ck_endpoint_enabled CHECK (enabled = (disabled_at IS NULL)),
                ADD CONSTRAINT ck_endpoint_disabled_reason CHECK (
                    disabled_reason IS NULL OR
                    (NOT enabled AND disabled_reason = 'ConsecutiveFailures'
                     AND failure_streak_count >= 10
                     AND disabled_at - failure_streak_started_at >= interval '120 hours'));
            """);

    // Only before tracking starts. Use a forward fix once any endpoint has history.
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE webhook_endpoints
                DROP COLUMN failure_streak_started_at,
                DROP COLUMN failure_streak_count,
                DROP COLUMN disabled_at,
                DROP COLUMN disabled_reason;
            """);
}
