using System.Net.Sockets;
using Npgsql;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class PostgresTransientFailureDetector : ITransientFailureDetector
{
    public bool IsTransient(Exception failure) => failure switch
    {
        NpgsqlException { IsTransient: true } => true,
        TimeoutException or SocketException or IOException => true,
        InvalidOperationException { Source: "Npgsql" } => true,
        AggregateException aggregate => aggregate.InnerExceptions.Any(IsTransient),
        _ => failure.InnerException is { } inner && IsTransient(inner)
    };
}
