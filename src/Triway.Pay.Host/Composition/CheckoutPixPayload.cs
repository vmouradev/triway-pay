using System.Globalization;
using System.Text;

namespace Triway.Pay.Host;

internal interface ICheckoutPixPayload
{
    string Build(string reference, long amountMinor, string merchant, Guid paymentId);
}

internal sealed class ReferencePixPayload : ICheckoutPixPayload
{
    public string Build(string reference, long amountMinor, string merchant, Guid paymentId) => reference;
}

internal sealed class SimulatedPixPayload : ICheckoutPixPayload
{
    private const string SimulatedKey = "simulado@triway.invalid";

    public string Build(string reference, long amountMinor, string merchant, Guid paymentId)
    {
        var body = Field("00", "01") + Field("01", "12") +
            Field("26", Field("00", "br.gov.bcb.pix") + Field("01", SimulatedKey)) +
            Field("52", "0000") + Field("53", "986") +
            Field("54", (amountMinor / 100m).ToString("0.00", CultureInfo.InvariantCulture)) +
            Field("58", "BR") + Field("59", Ascii(merchant, 25)) + Field("60", "SAO PAULO") +
            Field("62", Field("05", paymentId.ToString("N")[..25])) + "6304";
        return body + Crc16(body).ToString("X4", CultureInfo.InvariantCulture);
    }

    private static string Field(string id, string value) =>
        id + value.Length.ToString("00", CultureInfo.InvariantCulture) + value;

    private static string Ascii(string value, int max)
    {
        var plain = new StringBuilder();
        foreach (var c in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            var upper = char.ToUpperInvariant(c);
            plain.Append(upper is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or ' ' ? upper : ' ');
        }

        var text = string.Join(' ', plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return text.Length == 0 ? "LOJA" : text[..Math.Min(max, text.Length)].TrimEnd();
    }

    internal static int Crc16(string value)
    {
        var crc = 0xFFFF;
        foreach (var b in Encoding.ASCII.GetBytes(value))
        {
            crc ^= b << 8;
            for (var i = 0; i < 8; i++)
                crc = (crc & 0x8000) != 0 ? ((crc << 1) ^ 0x1021) & 0xFFFF : (crc << 1) & 0xFFFF;
        }

        return crc;
    }
}
