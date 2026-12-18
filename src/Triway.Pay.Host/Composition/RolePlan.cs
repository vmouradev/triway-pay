using Microsoft.Extensions.Configuration;

namespace Triway.Pay.Host;

internal sealed record RolePlan(bool IsApi, bool IsWorker)
{
    public static readonly RolePlan All = new(true, true);

    public bool IsSplit => !(IsApi && IsWorker);

    public static RolePlan Read(IConfiguration configuration) => configuration["Role"] switch
    {
        null or "" => All,
        var value when value.Equals("all", StringComparison.OrdinalIgnoreCase) => All,
        var value when value.Equals("api", StringComparison.OrdinalIgnoreCase) => new(true, false),
        var value when value.Equals("worker", StringComparison.OrdinalIgnoreCase) => new(false, true),
        _ => throw new HostConfigurationException("Defina Role como api, worker ou all.")
    };
}
