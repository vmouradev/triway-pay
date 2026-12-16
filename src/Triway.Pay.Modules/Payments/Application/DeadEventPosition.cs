using System.Globalization;

namespace Triway.Pay.Modules.Payments.Application;

public sealed record DeadEventPosition(DateTimeOffset DeadAt, Guid Id)
{
    internal string Encode(Guid tenantId) => $"{tenantId:N}.{DeadAt.UtcTicks:x16}.{Id:N}";

    internal static DeadEventPosition? Parse(Guid tenantId, string cursor)
    {
        const int encodedLength = 32 + 1 + 16 + 1 + 32;
        if (cursor.Length != encodedLength || cursor.Split('.') is not [var tenant, var time, var id] ||
            tenant != tenantId.ToString("N") ||
            !long.TryParse(time, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var ticks) ||
            ticks <= 0 || ticks >= DateTimeOffset.MaxValue.Ticks || ticks % TimeSpan.TicksPerMicrosecond != 0 ||
            !Guid.TryParseExact(id, "N", out var eventId))
            return null;

        var position = new DeadEventPosition(new DateTimeOffset(ticks, TimeSpan.Zero), eventId);
        return position.Encode(tenantId) == cursor ? position : null;
    }
}
