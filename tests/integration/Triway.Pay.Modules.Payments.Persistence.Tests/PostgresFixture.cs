using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17")
        .WithPassword(Guid.NewGuid().ToString("N"))
        .Build();

    public DbContextOptions<PaymentsDbContext> Options { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        var connectionString = new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString())
        {
            MaxPoolSize = 64
        };
        Options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(connectionString.ConnectionString, postgres => postgres.SetPostgresVersion(17, 0))
            .Options;
        await using var db = new PaymentsDbContext(Options);
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    public async Task<string> CreateEmptyDatabaseConnectionStringAsync()
    {
        var databaseName = $"b05_{Guid.NewGuid():N}";
        await using var connection = new NpgsqlConnection(_postgres.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"""CREATE DATABASE "{databaseName}" """, connection);
        await command.ExecuteNonQueryAsync();
        return new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = databaseName }
            .ConnectionString;
    }
}
