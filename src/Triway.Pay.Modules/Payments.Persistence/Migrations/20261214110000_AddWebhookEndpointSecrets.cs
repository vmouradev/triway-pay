using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Triway.Pay.Modules.Payments.Persistence.Migrations;

[DbContext(typeof(PaymentsDbContext))]
[Migration("20261214110000_AddWebhookEndpointSecrets")]
public sealed class AddWebhookEndpointSecrets : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE webhook_endpoint_secrets (
                tenant_id uuid NOT NULL,
                endpoint_id uuid NOT NULL,
                key_id text COLLATE "C" NOT NULL CHECK (
                    octet_length(key_id) BETWEEN 1 AND 128 AND key_id !~ '[^A-Za-z0-9_-]'),
                ciphertext bytea NOT NULL CHECK (octet_length(ciphertext) = 32),
                nonce bytea NOT NULL CHECK (octet_length(nonce) = 12),
                tag bytea NOT NULL CHECK (octet_length(tag) = 16),
                wrapped_dek bytea NOT NULL CHECK (octet_length(wrapped_dek) BETWEEN 33 AND 4096),
                kek_id text COLLATE "C" NOT NULL CHECK (octet_length(kek_id) BETWEEN 1 AND 512 AND btrim(kek_id) <> ''),
                created_at timestamptz NOT NULL,
                retired_at timestamptz CHECK (retired_at >= created_at + interval '24 hours'),
                PRIMARY KEY (tenant_id, endpoint_id, key_id),
                UNIQUE (tenant_id, endpoint_id, created_at),
                FOREIGN KEY (tenant_id, endpoint_id) REFERENCES webhook_endpoints (tenant_id, id)
            );
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE webhook_endpoint_secrets;");
}
