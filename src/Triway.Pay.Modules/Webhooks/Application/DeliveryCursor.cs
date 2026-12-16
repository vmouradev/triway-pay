using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Triway.Pay.Modules.Webhooks.Domain;

namespace Triway.Pay.Modules.Webhooks.Application;

internal sealed class DeliveryCursor(Guid tenant, Guid endpoint, WebhookDeliveryState? state)
{
    private const int TickDigits = 16;
    private const int GuidDigits = 32;
    private const int PositionLength = TickDigits + 1 + GuidDigits;
    private readonly string _prefix = $"v1:{tenant:N}:{endpoint:N}:{state}:";

    public string Encode(DeliverySummary last) => Encode(last.CreatedAt.UtcTicks, last.Id);

    private string Encode(long ticks, Guid id) =>
        Base64Url.EncodeToString(Encoding.ASCII.GetBytes($"{_prefix}{ticks:x16}:{id:N}"));

    public DeliveryPosition? Decode(string? cursor)
    {
        var bytes = _prefix.Length + PositionLength;
        if (cursor is null || cursor.Length != Base64Url.GetEncodedLength(bytes) || !Base64Url.IsValid(cursor))
            return null;

        Span<byte> buffer = stackalloc byte[bytes];
        if (!Base64Url.TryDecodeFromChars(cursor, buffer, out var length) || length != bytes)
            return null;

        var position = Encoding.ASCII.GetString(buffer[_prefix.Length..length]);
        if (!long.TryParse(position.AsSpan(0, TickDigits), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var ticks)
            || ticks <= 0 || ticks > DateTimeOffset.MaxValue.Ticks || ticks % TimeSpan.TicksPerMicrosecond != 0
            || !Guid.TryParseExact(position.AsSpan(TickDigits + 1), "N", out var id) || id == Guid.Empty
            || Encode(ticks, id) != cursor)
            return null;

        return new(new DateTimeOffset(ticks, TimeSpan.Zero), id);
    }
}
