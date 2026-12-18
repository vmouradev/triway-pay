using System.Text;
using QRCoder;
using Triway.Pay.App;

namespace Triway.Pay.Host;

internal sealed class CheckoutQr : ICheckoutQr
{
    public PixPattern Encode(string reference)
    {
        using var code = QRCodeGenerator.GenerateQrCode(reference, QRCodeGenerator.ECCLevel.M);
        var rows = code.ModuleMatrix;
        var path = new StringBuilder();
        for (var y = 0; y < rows.Count; y++)
            for (var x = 0; x < rows.Count; x++)
                if (rows[y][x])
                    path.Append($"M{x} {y}h1v1h-1z");
        return new(rows.Count, path.ToString());
    }
}
