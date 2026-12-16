using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214060000_AddApiClients")]
public sealed class AddApiClients : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE api_clients (
                tenant_id uuid NOT NULL REFERENCES tenants(id),
                client_id uuid NOT NULL,
                key_hash bytea NOT NULL CHECK (octet_length(key_hash) = 32),
                scopes text[] NOT NULL,
                created_at timestamptz NOT NULL,
                revoked_at timestamptz,
                PRIMARY KEY (tenant_id, client_id)
            );
            CREATE UNIQUE INDEX ux_api_clients_client_id ON api_clients (client_id);
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE api_clients;");
}
