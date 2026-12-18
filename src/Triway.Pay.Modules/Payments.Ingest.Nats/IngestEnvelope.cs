using System.Text.Json;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Ingest.Nats;

internal sealed record IngestEnvelope(int V, PaymentIngestRecord Record)
{
    public static byte[] Encode(PaymentIngestRecord record) =>
        JsonSerializer.SerializeToUtf8Bytes(new IngestEnvelope(1, record), JsonSerializerOptions.Web);

    public static PaymentIngestRecord Decode(byte[] data)
    {
        var envelope = JsonSerializer.Deserialize<IngestEnvelope>(data, JsonSerializerOptions.Web);
        if (envelope is not { V: 1, Record.Request: not null })
            throw new JsonException("Invalid or unsupported payment ingest envelope.");
        return envelope.Record;
    }

    public static byte[] Rejection(byte[] data, string reasonCode)
    {
        using var document = JsonDocument.Parse(data);
        return JsonSerializer.SerializeToUtf8Bytes(new { reasonCode, envelope = document.RootElement });
    }
}
