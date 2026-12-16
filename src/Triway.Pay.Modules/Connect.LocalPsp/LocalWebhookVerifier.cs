using System.Security.Cryptography;
using System.Text;

namespace Triway.Pay.Modules.Connect.LocalPsp;

public sealed class LocalWebhookVerifier(string secret)
{
    public const int Limit = 4096;
    private readonly byte[] key = !string.IsNullOrWhiteSpace(secret) && secret.Length >= 32
        ? Encoding.UTF8.GetBytes(secret)
        : throw new ArgumentException("Webhook:Secret requer pelo menos 32 caracteres.", nameof(secret));

    public bool Verify(string header, ReadOnlySpan<byte> body, long now)
    {
        var split = header.IndexOf(",v1=", StringComparison.Ordinal);
        if (body.Length > Limit || split is < 3 or > 21 || header.Length != split + 68 ||
            !header.StartsWith("t=", StringComparison.Ordinal) ||
            !long.TryParse(header.AsSpan(2, split - 2), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var time) ||
            time < now - 300 || time > now + 300)
            return false;

        Span<byte> signature = stackalloc byte[32];
        if (Convert.FromHexString(header.AsSpan(split + 4), signature, out _, out _) != System.Buffers.OperationStatus.Done)
            return false;
        using var mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        mac.AppendData(Encoding.ASCII.GetBytes(header[2..split] + "."));
        mac.AppendData(body);
        return CryptographicOperations.FixedTimeEquals(mac.GetHashAndReset(), signature);
    }
}
