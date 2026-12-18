using System.Net.Sockets;
using Npgsql;
using Triway.Pay.Modules.Payments.Persistence;

namespace Triway.Pay.Modules.Payments.Persistence.Tests;

public sealed class PostgresTransientFailureDetectorTests
{
    private readonly PostgresTransientFailureDetector _detector = new();

    public static TheoryData<Exception> Transient => new()
    {
        new NpgsqlException("connection broken", new IOException()),
        new TimeoutException(),
        new SocketException(),
        new InvalidOperationException("pool exhausted") { Source = "Npgsql" },
        new AggregateException(new TimeoutException()),
        new InvalidOperationException("wrapped", new NpgsqlException("down", new SocketException()))
    };

    public static TheoryData<Exception> Permanent => new()
    {
        new InvalidOperationException("model error"),
        new ArgumentException("bad input"),
        new NpgsqlException("syntax error")
    };

    [Theory]
    [MemberData(nameof(Transient))]
    public void ConnectionLossTimeoutAndPoolExhaustionAreTransient(Exception failure) =>
        Assert.True(_detector.IsTransient(failure));

    [Theory]
    [MemberData(nameof(Permanent))]
    public void ProgrammingAndValidationFailuresAreNotTransient(Exception failure) =>
        Assert.False(_detector.IsTransient(failure));
}
