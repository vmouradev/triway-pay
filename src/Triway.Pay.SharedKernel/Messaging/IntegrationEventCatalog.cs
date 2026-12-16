using System.Text.Json;

namespace Triway.Pay.SharedKernel.Messaging;

public interface IIntegrationEventSchema
{
    string Type { get; }
    int Version { get; }
    int MaxPayloadLength { get; }
    string ValidateAndNormalize(Guid aggregateId, DateTimeOffset occurredAtUtc, JsonElement payload);
}

public sealed class IntegrationEventCatalog(IEnumerable<IIntegrationEventSchema> schemas)
{
    private readonly Dictionary<string, IIntegrationEventSchema> byType =
        schemas.ToDictionary(schema => schema.Type, StringComparer.Ordinal);

    internal IIntegrationEventSchema? Resolve(string type) => byType.GetValueOrDefault(type);
}
