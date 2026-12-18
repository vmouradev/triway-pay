using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Triway.Pay.Modules.Identity.Application;

namespace Triway.Pay.Api;

public sealed class CredentialOutageCache(TimeSpan grace, TimeProvider clock, TimeSpan fresh = default)
{
    public const string Key = "Credentials:OutageGraceSeconds";
    public const string FreshKey = "Credentials:CacheSeconds";
    private const int Capacity = 4096;

    private readonly ConcurrentDictionary<Guid, (StoredApiCredential Credential, DateTimeOffset At)> _entries = new();
    private readonly Lock _gate = new();

    public bool IsEnabled => grace > TimeSpan.Zero || fresh > TimeSpan.Zero;

    public static void ValidateConfiguration(IConfiguration configuration)
    {
        Read(configuration, Key, 3600);
        Read(configuration, FreshKey, 30);
    }

    public static CredentialOutageCache From(IConfiguration configuration, TimeProvider clock) =>
        new(TimeSpan.FromSeconds(Read(configuration, Key, 3600)), clock,
            TimeSpan.FromSeconds(Read(configuration, FreshKey, 30)));

    public void Remember(Guid clientId, StoredApiCredential credential)
    {
        if (!IsEnabled)
            return;

        lock (_gate)
        {
            if (_entries.Count >= Capacity && !_entries.ContainsKey(clientId))
                _entries.TryRemove(_entries.MinBy(entry => entry.Value.At).Key, out _);
            _entries[clientId] = (credential, clock.GetUtcNow());
        }
    }

    public int Count => _entries.Count;

    public void Forget(Guid clientId) => _entries.TryRemove(clientId, out _);

    public StoredApiCredential? TryGetFresh(Guid clientId) =>
        Lookup(clientId, fresh, IsInclusive: false);

    public StoredApiCredential? TryGet(Guid clientId) =>
        Lookup(clientId, grace, IsInclusive: true);

    private StoredApiCredential? Lookup(Guid clientId, TimeSpan ttl, bool IsInclusive)
    {
        if (ttl <= TimeSpan.Zero)
            return null;

        if (_entries.TryGetValue(clientId, out var entry))
        {
            var age = clock.GetUtcNow() - entry.At;
            if (IsInclusive ? age <= ttl : age < ttl)
            {
                ApiMetrics.CacheLookup("credential", true);
                return entry.Credential;
            }
        }

        ApiMetrics.CacheLookup("credential", false);
        return null;
    }

    private static int Read(IConfiguration configuration, string key, int max)
    {
        if (configuration[key] is not { Length: > 0 } value)
            return 0;

        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
            seconds < 1 || seconds > max)
            throw new RateLimitConfigurationException(key);

        return seconds;
    }
}
