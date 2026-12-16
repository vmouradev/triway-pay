using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Triway.Pay.Lab;
using Triway.Pay.Modules.Payments.Persistence;

namespace Triway.Pay.EndToEnd.Tests;

/// <summary>O laboratorio (tools/Triway.Pay.Lab) contra o Host real em processo e um PostgreSQL descartavel.</summary>
[Collection("Host environment")]
public sealed class LabIntegrationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private string Connection
    {
        get
        {
            using var db = new PaymentsDbContext(postgres.Options);
            return db.Database.GetConnectionString()!;
        }
    }

    [Fact]
    public async Task S1AndS4PassAgainstTheRealHostAndTheVerifierFindsNothing()
    {
        await using var app = HostTests.Build(Connection);
        await app.StartAsync();
        var options = new LabOptions(new Uri(app.Urls.Single()), Connection, null, false, 600, ["S1", "S4"]);
        var output = new StringWriter();

        var exit = await LabApp.RunAsync(options, output, default);

        var text = output.ToString();
        Assert.True(exit == 0, text);
        Assert.Contains("[PASS] S1", text);
        Assert.Contains("[PASS] S4", text);
        Assert.Contains("invariantes 7/7", text);
        Assert.DoesNotContain("tpk_", text);
        await app.StopAsync();
    }

    [Fact]
    public async Task TheVerifierDetectsACapturedPaymentWithoutLedgerOrOutboxEvent()
    {
        var tenant = Guid.NewGuid();
        var payment = Guid.NewGuid();
        await using (var db = new PaymentsDbContext(postgres.Options))
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tenants (id, status, plan) VALUES ({tenant}, 'Active', 'lab')");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO payments (tenant_id, id, amount_minor, currency, state, version)
                VALUES ({tenant}, {payment}, 1000, 'BRL', 'Captured', 1)
                """);
        }

        await using var rows = new NpgsqlRowSource(Connection);
        var results = await new InvariantVerifier(rows).VerifyAsync([tenant], default);

        var failed = results.Where(r => !r.Passed).Select(r => r.Definition.Id).ToList();
        Assert.Equal(["I3", "I5"], failed);
        Assert.Contains(payment.ToString()[..8], results.Single(r => r.Definition.Id == "I3").Evidence);
    }

    [Fact]
    public async Task TheRowSourceRefusesAnyWrite()
    {
        await using var rows = new NpgsqlRowSource(Connection);
        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            rows.QueryAsync("WITH d AS (DELETE FROM tenants RETURNING id) SELECT id::text FROM d", null, null, default));
        Assert.Equal("25006", error.SqlState); // read_only_sql_transaction
    }
}
