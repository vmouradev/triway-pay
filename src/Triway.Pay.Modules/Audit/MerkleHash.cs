using System.Security.Cryptography;

namespace Triway.Pay.Modules.Audit;

internal static class MerkleHash
{
    private const byte LeafPrefix = 0x00;
    private const byte NodePrefix = 0x01;
    internal static readonly string Empty = Digest([]);

    private static string Digest(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    internal static string Leaf(ReadOnlySpan<byte> data) => Digest([LeafPrefix, .. data]);

    internal static string Parent(string left, string right) =>
        Digest([NodePrefix, .. Convert.FromHexString(left), .. Convert.FromHexString(right)]);

    internal static bool Valid(string? hash) => hash is { Length: SHA256.HashSizeInBytes * 2 }
        && hash.All(char.IsAsciiHexDigitLower);

    internal static bool Matches(string computed, string expected) => Valid(expected)
        && CryptographicOperations.FixedTimeEquals(Convert.FromHexString(computed), Convert.FromHexString(expected));
}
