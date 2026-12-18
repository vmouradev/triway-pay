using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Api;

public sealed class CachedPaymentReader(IPaymentReader inner, TimeSpan ttl, TimeProvider clock) : IPaymentReader
{
    public const string Key = "PaymentRead:CacheSeconds";
    private const int Capacity = 50_000;

    private sealed record Snapshot(Guid Id, TenantId TenantId, long AmountMinor, string Currency, PaymentState State,
        long Version, DateTimeOffset At);

    private readonly ConcurrentDictionary<(Guid Tenant, Guid Payment), Snapshot> _entries = new();
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Payment), Task<PaymentOrder?>> _loading = new();
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Payment), (PaymentDetail Detail, DateTimeOffset At)> _details = new();

    public static TimeSpan? ReadTtl(IConfiguration configuration)
    {
        if (configuration[Key] is not { Length: > 0 } value)
            return null;

        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds is < 1 or > 30)
            throw new RateLimitConfigurationException(Key);

        return TimeSpan.FromSeconds(seconds);
    }

    public async Task<PaymentOrder?> FindAsync(TenantId tenantId, Guid paymentId, CancellationToken cancellationToken = default)
    {
        var key = (tenantId.Value, paymentId);
        if (_entries.TryGetValue(key, out var hit) && clock.GetUtcNow() - hit.At < ttl && hit.TenantId == tenantId)
        {
            ApiMetrics.CacheLookup("payment_read", true);
            return Rehydrate(hit);
        }

        ApiMetrics.CacheLookup("payment_read", false);

        var load = _loading.GetOrAdd(key, static (_, state) => state.Self.LoadAsync(state.Tenant, state.Payment),
            (Self: this, Tenant: tenantId, Payment: paymentId));
        _ = load.ContinueWith(_ => _loading.TryRemove(new KeyValuePair<(Guid, Guid), Task<PaymentOrder?>>(key, load)),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        var order = await load.WaitAsync(cancellationToken);
        return order is null ? null : Rehydrate(ToSnapshot(order));
    }

    public async Task<PaymentDetail?> FindDetailAsync(TenantId tenantId, Guid paymentId, CancellationToken ct)
    {
        var key = (tenantId.Value, paymentId);
        if (_details.TryGetValue(key, out var hit) && clock.GetUtcNow() - hit.At < ttl)
        {
            ApiMetrics.CacheLookup("payment_detail", true);
            return hit.Detail;
        }

        ApiMetrics.CacheLookup("payment_detail", false);
        var detail = await inner.FindDetailAsync(tenantId, paymentId, ct);
        if (detail is not null)
            StoreDetail(key, detail);
        return detail;
    }

    private void StoreDetail((Guid, Guid) key, PaymentDetail detail)
    {
        if (_details.Count >= Capacity && !_details.ContainsKey(key))
        {
            var now = clock.GetUtcNow();
            foreach (var expired in _details.Where(entry => now - entry.Value.At >= ttl).Take(1_000))
                _details.TryRemove(expired.Key, out _);
            if (_details.Count >= Capacity)
                return;
        }

        _details[key] = (detail, clock.GetUtcNow());
    }

    private async Task<PaymentOrder?> LoadAsync(TenantId tenantId, Guid paymentId)
    {
        var order = await inner.FindAsync(tenantId, paymentId, CancellationToken.None);
        if (order is not null && order.TenantId == tenantId)
            Store((tenantId.Value, paymentId), ToSnapshot(order));
        return order;
    }

    private Snapshot ToSnapshot(PaymentOrder order) => new(order.Id, order.TenantId, order.Amount.AmountMinor,
        order.Amount.Currency, order.State, order.Version, clock.GetUtcNow());

    private void Store((Guid, Guid) key, Snapshot snapshot)
    {
        if (_entries.Count >= Capacity && !_entries.ContainsKey(key))
        {
            var now = clock.GetUtcNow();
            foreach (var expired in _entries.Where(entry => now - entry.Value.At >= ttl).Take(1_000))
                _entries.TryRemove(expired.Key, out _);
            if (_entries.Count >= Capacity)
                return;
        }

        _entries[key] = snapshot;
    }

    private PaymentOrder Rehydrate(Snapshot s) => PaymentOrder.Rehydrate(s.Id, s.TenantId,
        Money.Create(s.AmountMinor, s.Currency), s.State, s.Version, clock);
}
