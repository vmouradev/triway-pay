namespace Triway.Pay.Modules.Vaep;

public interface INonceStore
{
    bool Used(Guid tenant, Guid nonce);
    Reason? TryRecord(SimulatedEffect effect);
}

public sealed class MemoryNonceStore : INonceStore
{
    private readonly int maxTenants;
    private readonly int perTenant;
    private readonly Dictionary<Guid, Dictionary<Guid, SimulatedEffect>> entries = new();
    private readonly Lock gate = new();

    public MemoryNonceStore(int maxTenants = 64, int perTenant = 256)
    {
        if (maxTenants is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(maxTenants));
        if (perTenant is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(perTenant));
        this.maxTenants = maxTenants;
        this.perTenant = perTenant;
    }

    public bool Used(Guid tenant, Guid nonce)
    {
        lock (gate) return entries.TryGetValue(tenant, out var row) && row.ContainsKey(nonce);
    }

    public Reason? TryRecord(SimulatedEffect effect)
    {
        if (effect.IntentDigest is not { Length: 64 } || effect.TenantId == Guid.Empty || effect.Nonce == Guid.Empty)
            return Reason.InvalidIntent;

        lock (gate)
        {
            if (!entries.TryGetValue(effect.TenantId, out var row))
            {
                if (entries.Count >= maxTenants) return Reason.Capacity;
                entries.Add(effect.TenantId, row = new());
            }
            if (row.ContainsKey(effect.Nonce)) return Reason.Replay;
            if (row.Count >= perTenant) return Reason.Capacity;
            row.Add(effect.Nonce, effect);
            return null;
        }
    }

    public IReadOnlyList<SimulatedEffect> Effects(Guid tenant)
    {
        lock (gate) return entries.TryGetValue(tenant, out var row) ? row.Values.ToArray() : [];
    }
}

public sealed record AuditEntry(Guid TenantId, Guid RequesterId, Guid IntentId, DateTimeOffset At,
    bool Execution, PolicyDecision Decision);

public interface IVaepAuditSink
{
    void Record(AuditEntry entry);
}

public sealed class MemoryAuditSink : IVaepAuditSink
{
    private readonly Queue<AuditEntry> records = new();
    private readonly Lock gate = new();

    public void Record(AuditEntry entry)
    {
        lock (gate)
        {
            if (records.Count == 4096) records.Dequeue();
            records.Enqueue(entry);
        }
    }

    public IReadOnlyList<AuditEntry> For(Guid tenant)
    {
        lock (gate) return records.Where(x => x.TenantId == tenant).ToArray();
    }
}
