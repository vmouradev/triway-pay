using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;

namespace Triway.Pay.Modules.Payments.Persistence;

internal sealed class PooledReads(DbContextOptions<PaymentsDbContext> options)
{
    private readonly PooledDbContextFactory<PaymentsDbContext> contexts = new(options);

    public async ValueTask<ReadLease> LeaseAsync(CancellationToken ct)
    {
        var db = await contexts.CreateDbContextAsync(ct);
        try
        {
            await db.Database.OpenConnectionAsync(ct);
        }
        catch
        {
            await new ReadLease(db).DisposeAsync();
            throw;
        }
        return new(db);
    }
}

internal readonly struct ReadLease(PaymentsDbContext db) : IAsyncDisposable
{
    public NpgsqlConnection Connection => (NpgsqlConnection)db.Database.GetDbConnection();

    public async ValueTask DisposeAsync()
    {
        try
        {
            await db.Database.CloseConnectionAsync();
        }
        finally
        {
            await db.DisposeAsync();
        }
    }
}
