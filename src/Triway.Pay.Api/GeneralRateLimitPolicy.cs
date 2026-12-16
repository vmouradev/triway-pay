using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace Triway.Pay.Api;

public sealed class RateLimitConfigurationException(string key) : InvalidOperationException(
    $"Defina {key} como inteiro entre 1 e 100000.");

public sealed record GeneralRateLimitOptions(int Authenticated, int Anonymous, int Webhook)
{
    public static GeneralRateLimitOptions Read(IConfiguration configuration)
    {
        int ReadLimit(string group, int fallback)
        {
            var key = $"RateLimiting:{group}:PermitPerMinute";
            if (configuration[key] is not { } value)
                return fallback;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var limit)
                || limit is < 1 or > 100000)
                throw new RateLimitConfigurationException(key);
            return limit;
        }

        return new(ReadLimit("Authenticated", 600), ReadLimit("Anonymous", 60), ReadLimit("Webhook", 300));
    }
}

public static class GeneralRateLimitPolicy
{
    private static bool IsWebhook(HttpContext http) => http.Request.Path.StartsWithSegments("/v1/psp/webhooks");

    private static (Guid Tenant, Guid Client, bool Cookie)? Identity(HttpContext http)
    {
        if (http.Features.Get<AuthenticatedContext>()?.Principal is { } principal)
            return (principal.TenantId.Value, principal.ClientId, false);

        if (http.User.Identity is ClaimsIdentity { IsAuthenticated: true } identity &&
            Guid.TryParse(identity.FindFirst("tenant_id")?.Value, out var tenant) &&
            Guid.TryParse(identity.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var user))
            return (tenant, user, true);

        return null;
    }

    // IPv6 é agregado por /64: um único host controla 2^64 endereços e contornaria o limite por IP.
    public static string IpKey(System.Net.IPAddress? address)
    {
        if (address is null)
            return "unknown";
        var v6 = address.MapToIPv6();
        if (v6.IsIPv4MappedToIPv6)
            return v6.MapToIPv4().ToString();
        var bytes = v6.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new System.Net.IPAddress(bytes).ToString() + "/64";
    }

    public static PartitionedRateLimiter<HttpContext> CreateIpLimiter(GeneralRateLimitOptions limits) =>
        PartitionedRateLimiter.Create<HttpContext, (bool Webhook, string Ip)>(http =>
        {
            var webhook = IsWebhook(http);
            if (!webhook && Identity(http) != null)
                return RateLimitPartition.GetNoLimiter((false, ""));
            return Bucket((webhook, IpKey(http.Connection.RemoteIpAddress)), webhook ? limits.Webhook : limits.Anonymous);
        });

    public static PartitionedRateLimiter<HttpContext> Create(GeneralRateLimitOptions limits) =>
        Create(limits, CreateIpLimiter(limits));

    public static PartitionedRateLimiter<HttpContext> Create(GeneralRateLimitOptions limits,
        PartitionedRateLimiter<HttpContext> ips)
    {
        var clients = PartitionedRateLimiter.Create<HttpContext, (Guid, Guid, bool)>(http =>
            !IsWebhook(http) && Identity(http) is { } key
                ? Bucket(key, limits.Authenticated)
                : RateLimitPartition.GetNoLimiter((Guid.Empty, Guid.Empty, false)));
        return PartitionedRateLimiter.CreateChained(ips, clients);
    }

    private static RateLimitPartition<T> Bucket<T>(T key, int limit) =>
        RateLimitPartition.GetTokenBucketLimiter(key, _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = limit,
            TokensPerPeriod = limit,
            ReplenishmentPeriod = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });

    internal static Task Reject(HttpContext http, RateLimitLease? lease)
    {
        var seconds = lease is not null && lease.TryGetMetadata(MetadataName.RetryAfter, out var delay)
            ? Math.Max(1, (int)Math.Ceiling(delay.TotalSeconds)) : 60;
        http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        http.Response.Headers.CacheControl = "no-store";
        return Results.Problem(statusCode: StatusCodes.Status429TooManyRequests).ExecuteAsync(http);
    }

    internal static void UseIpCheck(WebApplication app)
    {
        var ips = app.Services.GetRequiredService<IpRateGate>().Limiter;
        app.Use(async (http, next) =>
        {
            // Consulta as estatisticas sem cobrar: valida o IP antes da busca de credencial sem cobrar duas vezes.
            if (ips.GetStatistics(http) is { CurrentAvailablePermits: <= 0 })
                await Reject(http, null);
            else
                await next(http);
        });
    }
}

// Challenges and forbids terminate before UseRateLimiter, which must stay after authorization for exports.
internal sealed class RateLimitedAuthorizationResultHandler(PartitionedRateLimiter<HttpContext> limiter)
    : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler inner = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy,
        PolicyAuthorizationResult result)
    {
        if (!result.Succeeded)
        {
            using var lease = limiter.AttemptAcquire(context);
            if (!lease.IsAcquired)
            {
                await GeneralRateLimitPolicy.Reject(context, lease);
                return;
            }
        }
        await inner.HandleAsync(next, context, policy, result);
    }
}

internal sealed record IpRateGate(PartitionedRateLimiter<HttpContext> Limiter);
