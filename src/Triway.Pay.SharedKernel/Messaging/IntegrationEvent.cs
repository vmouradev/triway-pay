using System.Text.Json;
using System.Text.Json.Serialization;

namespace Triway.Pay.SharedKernel.Messaging;

public sealed record IntegrationEvent
{
    [JsonConstructor]
    public IntegrationEvent(Guid eventId, string type, int schemaVersion, Guid tenantId, Guid aggregateId,
        long aggregateVersion, DateTimeOffset occurredAtUtc, string? correlationId, string? causationId, string payload)
        : this(eventId, type, schemaVersion, tenantId, aggregateId, aggregateVersion, occurredAtUtc,
            correlationId, causationId, payload, null) { }

    public IntegrationEvent(Guid eventId, string type, int schemaVersion, Guid tenantId, Guid aggregateId,
        long aggregateVersion, DateTimeOffset occurredAtUtc, string? correlationId, string? causationId, string payload,
        IntegrationEventCatalog? catalog)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(eventId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(aggregateId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(schemaVersion);
        ArgumentOutOfRangeException.ThrowIfNegative(aggregateVersion);
        if (occurredAtUtc == default || occurredAtUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("The event timestamp must be initialized in UTC.", nameof(occurredAtUtc));

        ValidateIdentifier(type, nameof(type));
        if (correlationId is not null)
            ValidateIdentifier(correlationId, nameof(correlationId));
        if (causationId is not null)
            ValidateIdentifier(causationId, nameof(causationId));

        ArgumentException.ThrowIfNullOrWhiteSpace(payload);
        const int emptyPayloadLimit = 64;
        var schema = catalog?.Resolve(type);
        if (schema != null && schema.Version != schemaVersion)
            throw new ArgumentException("Unsupported event schema version.", nameof(schemaVersion));
        if (payload.Length > (schema?.MaxPayloadLength ?? emptyPayloadLimit))
            throw new ArgumentException("The event payload exceeds the allowed size.", nameof(payload));

        try
        {
            using var json = JsonDocument.Parse(payload);
            if (schema != null)
                Payload = schema.ValidateAndNormalize(aggregateId, occurredAtUtc, json.RootElement);
            else
            {
                if (json.RootElement.ValueKind != JsonValueKind.Object || json.RootElement.EnumerateObject().MoveNext())
                    throw new ArgumentException("The event payload must be an empty JSON object.", nameof(payload));
                Payload = "{}";
            }
        }
        catch (JsonException)
        {
            throw new ArgumentException("The event payload contains invalid JSON.", nameof(payload));
        }

        EventId = eventId;
        Type = type;
        SchemaVersion = schemaVersion;
        TenantId = tenantId;
        AggregateId = aggregateId;
        AggregateVersion = aggregateVersion;
        OccurredAtUtc = occurredAtUtc;
        CorrelationId = correlationId;
        CausationId = causationId;
    }

    public Guid EventId { get; }
    public string Type { get; }
    public int SchemaVersion { get; }
    public Guid TenantId { get; }
    public Guid AggregateId { get; }
    public long AggregateVersion { get; }
    public DateTimeOffset OccurredAtUtc { get; }
    public string? CorrelationId { get; }
    public string? CausationId { get; }
    public string Payload { get; }

    private static void ValidateIdentifier(string value, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameter);
        if (value.Length > 128 || value.Any(character =>
                !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_')))
            throw new ArgumentException("The event identifier is invalid.", parameter);
    }
}
