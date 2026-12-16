using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214020000_RecoverOpenPaymentAttempts")]
public sealed class RecoverOpenPaymentAttempts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE payment_attempts DROP CONSTRAINT payment_attempts_state_check;
            ALTER TABLE payment_attempts ADD CONSTRAINT payment_attempts_state_check
                CHECK (state IN ('Processing', 'Unknown', 'Pending', 'Authorized', 'Captured', 'Declined',
                                 'Expired', 'Cancelled'));

            DROP INDEX ix_payment_attempts_stuck;
            CREATE INDEX ix_payment_attempts_stuck ON payment_attempts (tenant_id, created_at, id)
                WHERE state IN ('Processing', 'Unknown', 'Pending', 'Authorized');
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The previous constraint rejects existing Expired or Cancelled rows. Preserve history with a forward fix.
        migrationBuilder.Sql("""
            ALTER TABLE payment_attempts DROP CONSTRAINT payment_attempts_state_check;
            ALTER TABLE payment_attempts ADD CONSTRAINT payment_attempts_state_check
                CHECK (state IN ('Processing', 'Unknown', 'Pending', 'Authorized', 'Captured', 'Declined'));

            DROP INDEX ix_payment_attempts_stuck;
            CREATE INDEX ix_payment_attempts_stuck ON payment_attempts (tenant_id, created_at, id)
                WHERE state = 'Processing';
            """);
    }
}
