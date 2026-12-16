using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214190000_AddUserMembership")]
public sealed class AddUserMembership : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE user_membership (
                issuer text COLLATE "C" NOT NULL CHECK (btrim(issuer) <> ''),
                subject text COLLATE "C" NOT NULL CHECK (btrim(subject) <> ''),
                tenant_id uuid NOT NULL REFERENCES tenants(id) CHECK (tenant_id <> '00000000-0000-0000-0000-000000000000'),
                user_id uuid NOT NULL CHECK (user_id <> '00000000-0000-0000-0000-000000000000'),
                roles text[] NOT NULL CHECK (cardinality(roles) > 0 AND array_ndims(roles) = 1
                    AND array_position(roles, NULL) IS NULL AND roles <@ ARRAY['Viewer','Operator','Admin']),
                status text NOT NULL CHECK (status IN ('Active','Disabled')),
                created_at timestamptz NOT NULL DEFAULT statement_timestamp(),
                PRIMARY KEY (issuer, subject)
            );
            """);

    // After provisioning, preserve memberships and apply a forward fix.
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            LOCK TABLE user_membership IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT FROM user_membership) THEN
                    RAISE EXCEPTION 'Memberships exist. Apply a forward fix.';
                END IF;
            END $$;
            DROP TABLE user_membership;
            """);
}
