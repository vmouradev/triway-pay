using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Triway.Pay.Modules.Payments.Persistence;

namespace Triway.Pay.EndToEnd.Tests;

public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17")
        .WithPassword(Guid.NewGuid().ToString("N"))
        .Build();

    internal DbContextOptions<PaymentsDbContext> Options { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        Options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(_postgres.GetConnectionString(), postgres => postgres.SetPostgresVersion(17, 0))
            .Options;
        await using var db = new PaymentsDbContext(Options);
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();
}
