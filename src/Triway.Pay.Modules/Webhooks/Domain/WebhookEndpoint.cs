using System.Text;
using Triway.Pay.Modules.Webhooks.Application;

namespace Triway.Pay.Modules.Webhooks.Domain;

public sealed class WebhookEndpoint
{
    public Guid Id { get; }
    public Guid TenantId { get; }
    public string Url { get; }
    public IReadOnlyList<string> EventTypes { get; }
    public bool Enabled { get; }
    public DateTimeOffset? DisabledAt { get; private init; }
    public string? DisabledReason { get; private init; }
    public DateTimeOffset CreatedAtUtc { get; }

    public WebhookEndpoint(Guid id, Guid tenantId, ValidatedDestination destination, IReadOnlyList<string> eventTypes,
        bool enabled, DateTimeOffset createdAtUtc)
        : this(id, tenantId, destination?.Uri.OriginalString ?? throw new ArgumentNullException(nameof(destination)),
            eventTypes, enabled, createdAtUtc) { }

    private WebhookEndpoint(Guid id, Guid tenantId, string url, IReadOnlyList<string> eventTypes,
        bool enabled, DateTimeOffset createdAtUtc)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Encoding.UTF8.GetByteCount(url), 2048, nameof(url));
        ArgumentOutOfRangeException.ThrowIfEqual(createdAtUtc, default);
        Id = id;
        TenantId = tenantId;
        Url = url;
        EventTypes = ValidateTypes(eventTypes);
        Enabled = enabled;
        CreatedAtUtc = createdAtUtc.ToUniversalTime();
    }

    public static IReadOnlyList<string> ValidateTypes(IReadOnlyList<string> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        if (types.Count is < 1 or > 20)
            throw new ArgumentException("Expected 1 to 20 event types.", nameof(types));
        var copy = types.ToArray();
        foreach (var type in copy)
            if (string.IsNullOrEmpty(type) || type.Length > 128 ||
                type.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_')))
                throw new ArgumentException("Invalid event identifier.", nameof(types));
        return Array.AsReadOnly(copy);
    }

    public static WebhookEndpoint Restore(Guid id, Guid tenantId, string url, string[] eventTypes,
        bool enabled, DateTimeOffset createdAtUtc, DateTimeOffset? disabledAt = null, string? disabledReason = null) =>
        new(id, tenantId, url, eventTypes, enabled, createdAtUtc)
        {
            DisabledAt = disabledAt,
            DisabledReason = disabledReason
        };
}
