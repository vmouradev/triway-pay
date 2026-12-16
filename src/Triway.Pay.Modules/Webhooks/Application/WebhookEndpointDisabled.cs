using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Triway.Pay.SharedKernel.Messaging;

namespace Triway.Pay.Modules.Webhooks.Application;

public sealed class WebhookEndpointDisabled : IIntegrationEventSchema
{
    public const string EventType = nameof(WebhookEndpointDisabled);
    public const int Version = 1;
    public const string ConsecutiveFailures = nameof(ConsecutiveFailures);
    public const string LogEvent = "webhook.endpoint.disabled";

    public string Type => EventType;
    int IIntegrationEventSchema.Version => Version;
    public int MaxPayloadLength => 256;

    public static bool AllowsLogField(string name, string value) =>
        name == "reason" && value == ConsecutiveFailures;

    public static Guid EventId(Guid endpointId, DateTimeOffset disabledAt)
    {
        Span<byte> input = stackalloc byte[24];
        endpointId.TryWriteBytes(input, bigEndian: true, out _);
        BinaryPrimitives.WriteInt64BigEndian(input[16..], disabledAt.UtcTicks);
        var hash = SHA256.HashData(input);
        hash[6] = (byte)((hash[6] & 0x0f) | 0x80);
        hash[8] = (byte)((hash[8] & 0x3f) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }

    public static string Payload(Guid endpointId, DateTimeOffset disabledAt) =>
        JsonSerializer.Serialize(new { endpointId, disabledAt, reason = ConsecutiveFailures });

    public string ValidateAndNormalize(Guid aggregateId, DateTimeOffset occurredAtUtc, JsonElement payload)
    {
        var canonical = Payload(aggregateId, occurredAtUtc);
        using var expected = JsonDocument.Parse(canonical);
        if (!JsonElement.DeepEquals(payload, expected.RootElement))
            throw new ArgumentException("Invalid endpoint notice.", nameof(payload));
        return canonical;
    }
}
