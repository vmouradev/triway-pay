using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class ReadPoolOverflowTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Theory]
    [InlineData(1, 1023, true, 64)]
    [InlineData(1, 1024, true, 64)]
    [InlineData(1, 1024, false, 64)]
    [InlineData(1, 1024, true, 0)]
    [InlineData(16, 1024, true, 64)]
    public async Task LastReadReturnsItsConnectorAfterCancelledWaitersFillTheContextPool(
        int capacity, int waiters, bool noReset, int autoPrepare)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var settings = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port,
            Database = "test", Username = "test", SslMode = SslMode.Disable,
            MaxPoolSize = capacity, Timeout = 2, MaxAutoPrepare = autoPrepare, NoResetOnClose = noReset
        };
        var builder = new NpgsqlDataSourceBuilder(settings.ConnectionString);
        builder.ConfigureTypeLoading(o => o.EnableTypeLoading(false));
        await using var source = builder.Build();
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(source, pg => pg.SetPostgresVersion(17, 0)).Options;
        var reads = new PooledReads(options);
        var peers = new List<TcpClient>();
        var holders = new List<ReadLease>();
        var probes = new List<NpgsqlConnection>();
        try
        {
            for (var i = 0; i < capacity; i++)
            {
                var handshake = AcceptStartupAsync(listener, (byte)(42 + i), deadline.Token);
                holders.Add(await reads.LeaseAsync(deadline.Token));
                peers.Add(await handshake);
            }
            var connections = holders.Select(h => h.Connection).ToArray();
            using var cancel = new CancellationTokenSource();
            var pending = Enumerable.Range(0, waiters).Select(_ => reads.LeaseAsync(cancel.Token).AsTask()).ToArray();
            Assert.All(pending, t => Assert.False(t.IsCompleted));
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(pending));
            Assert.All(pending, t => Assert.True(t.IsCanceled));

            foreach (var holder in holders)
                await holder.DisposeAsync();

            var open = connections.Count(c => c.State == System.Data.ConnectionState.Open);
            output.WriteLine($"Open after dispose: {open}/{capacity}");
            for (var i = 0; i < capacity; i++)
                probes.Add(await source.OpenConnectionAsync(deadline.Token));
            Assert.Equal(0, open);
            Assert.Equal(Enumerable.Range(42, capacity), probes.Select(c => c.ProcessID).Order());
        }
        finally
        {
            foreach (var probe in probes)
                await probe.DisposeAsync();
            foreach (var peer in peers)
                peer.Dispose();
        }
    }

    // Only PostgreSQL startup is needed. An extra physical connection cannot complete a handshake.
    private static async Task<TcpClient> AcceptStartupAsync(TcpListener listener, byte pid, CancellationToken ct)
    {
        var client = await listener.AcceptTcpClientAsync(ct);
        var stream = client.GetStream();
        var length = new byte[4];
        await stream.ReadExactlyAsync(length, ct);
        await stream.ReadExactlyAsync(new byte[BinaryPrimitives.ReadInt32BigEndian(length) - 4], ct);
        using var reply = new MemoryStream();
        void Frame(char type, byte[] payload)
        {
            reply.WriteByte((byte)type);
            BinaryPrimitives.WriteInt32BigEndian(length, payload.Length + 4);
            reply.Write(length);
            reply.Write(payload);
        }
        Frame('R', new byte[4]);
        Frame('S', Encoding.ASCII.GetBytes("server_version\017.0\0"));
        Frame('S', Encoding.ASCII.GetBytes("client_encoding\0UTF8\0"));
        Frame('S', Encoding.ASCII.GetBytes("standard_conforming_strings\0on\0"));
        Frame('K', [0, 0, 0, pid, 0, 0, 0, 0]);
        Frame('Z', [(byte)'I']);
        await stream.WriteAsync(reply.ToArray(), ct);
        return client;
    }
}
