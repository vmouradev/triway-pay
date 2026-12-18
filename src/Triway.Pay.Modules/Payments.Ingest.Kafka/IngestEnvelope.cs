using System.Globalization;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Triway.Pay.Modules.Payments.Application;

namespace Triway.Pay.Modules.Payments.Ingest.Kafka;

internal sealed record IngestEnvelope(int V, PaymentIngestRecord Record)
{
    private const string AttemptHeader = "DeliveryAttempt";
    private const string DueHeader = "NotBeforeUtc";

    public static Message<string, byte[]> Message(PaymentIngestRecord record, int attempt = 1, DateTimeOffset? due = null)
    {
        var headers = new Headers { { AttemptHeader, Encoding.ASCII.GetBytes(attempt.ToString(CultureInfo.InvariantCulture)) } };
        if (due.HasValue)
            headers.Add(DueHeader, Encoding.ASCII.GetBytes(due.Value.ToString("O", CultureInfo.InvariantCulture)));
        return new() { Key = record.PaymentId.ToString("D"), Value = Encode(record), Headers = headers };
    }

    public static int Attempt(Headers headers) =>
        headers.TryGetLastBytes(AttemptHeader, out var bytes) &&
        int.TryParse(Encoding.ASCII.GetString(bytes), NumberStyles.None, CultureInfo.InvariantCulture, out var attempt)
        && attempt > 0 ? attempt : throw new InvalidDataException("Invalid delivery attempt.");

    public static DateTimeOffset Due(Headers headers) =>
        headers.TryGetLastBytes(DueHeader, out var bytes)
            ? DateTimeOffset.ParseExact(Encoding.ASCII.GetString(bytes), "O", CultureInfo.InvariantCulture)
            : DateTimeOffset.MinValue;

    private static byte[] Encode(PaymentIngestRecord record) =>
        JsonSerializer.SerializeToUtf8Bytes(new IngestEnvelope(1, record), JsonSerializerOptions.Web);

    public static PaymentIngestRecord Decode(byte[] data)
    {
        var envelope = JsonSerializer.Deserialize<IngestEnvelope>(data, JsonSerializerOptions.Web);
        if (envelope is not { V: 1, Record.Request: not null }
            || envelope.Record.TenantId.Value == Guid.Empty || envelope.Record.PaymentId == Guid.Empty)
            throw new JsonException("Invalid or unsupported payment ingest envelope.");
        return envelope.Record;
    }

    public static byte[] Malformed(byte[] data) =>
        JsonSerializer.SerializeToUtf8Bytes(new { reasonCode = "malformed", payloadBase64 = Convert.ToBase64String(data) });

    public static byte[] Rejection(byte[] data, string reasonCode)
    {
        using var document = JsonDocument.Parse(data);
        return JsonSerializer.SerializeToUtf8Bytes(new { reasonCode, envelope = document.RootElement });
    }
}
