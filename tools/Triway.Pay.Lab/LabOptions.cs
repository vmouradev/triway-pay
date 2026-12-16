using Npgsql;

namespace Triway.Pay.Lab;

/// <summary>Configuração do laboratório. Só aceita alvos em loopback: o laboratório nunca roda contra ambiente real.</summary>
public sealed record LabOptions(Uri BaseUrl, string WriteConnection, string? ReadConnection, bool LocalPsp,
    int AuthenticatedLimit, IReadOnlyList<string> Only)
{
    public const string DefaultBaseUrl = "http://127.0.0.1:5090";

    public static LabOptions FromEnvironment(IReadOnlyList<string> only, Func<string, string?> env)
    {
        var write = env("LAB_DB_WRITE") ?? throw new LabConfigurationException("Defina LAB_DB_WRITE (banco dedicado do laboratório).");
        var limit = int.TryParse(env("LAB_AUTH_LIMIT"), out var parsed) && parsed is >= 1 and <= 100000 ? parsed : 600;
        var options = new LabOptions(new Uri(env("LAB_BASE_URL") ?? DefaultBaseUrl), write, env("LAB_DB_READ"),
            env("LAB_LOCAL_PSP") == "1", limit, only);
        options.EnsureLoopback();
        return options;
    }

    public void EnsureLoopback()
    {
        if (BaseUrl.Scheme is not ("http" or "https") || !IsLoopback(BaseUrl.Host))
            throw new LabConfigurationException("O laboratório só aceita LAB_BASE_URL em 127.0.0.1 ou localhost.");
        foreach (var connection in new[] { WriteConnection, ReadConnection }.OfType<string>())
            if (!IsLoopback(new NpgsqlConnectionStringBuilder(connection).Host ?? ""))
                throw new LabConfigurationException("O laboratório só aceita banco em 127.0.0.1 ou localhost.");
    }

    private static bool IsLoopback(string host) => host is "127.0.0.1" or "localhost";
}

public sealed class LabConfigurationException(string message) : Exception(message);
