using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Triway.Pay.Modules.Audit;

namespace Triway.Pay.AuditVerify;

internal sealed record AuditProof(int FormatVersion, Guid EventId, int LeafIndex, byte[] Event,
    Proof Proof, Checkpoint Checkpoint)
{
    public bool Matches(byte[] bytes)
    {
        // OfflineVerifier has already established that these bytes are a canonical AuditEvent.
        using var document = JsonDocument.Parse(bytes);
        return LeafIndex == Proof.Position && bytes.AsSpan().SequenceEqual(Event)
            && Guid.TryParse(document.RootElement.GetProperty("eventId").GetString(), out var id) && id == EventId;
    }
}

internal static class Inputs
{
    private sealed record PublicKeyFile(string Kid, byte[] PublicKey);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 4
    };

    private static T Parse<T>(byte[] bytes) where T : class =>
        JsonSerializer.Deserialize<T>(bytes, Options) ?? throw new InvalidDataException();

    public static AuditProof Response(byte[] bytes)
    {
        var value = Parse<AuditProof>(bytes);
        if (value.FormatVersion != 1 || value.EventId == Guid.Empty || value.LeafIndex < 0
            || value.Proof.Kind != "inclusion" || value.Checkpoint.Size < 1)
            throw new InvalidDataException();
        return value;
    }

    public static Checkpoint Previous(byte[] bytes)
    {
        var value = Parse<Checkpoint>(bytes);
        if (value.FormatVersion != 1 || value.Size < 1 || value.Algorithm != "ECDSA-P256-SHA256-P1363"
            || string.IsNullOrEmpty(value.KeyId) || Convert.FromBase64String(value.Signature).Length != 64)
            throw new InvalidDataException();
        return value;
    }

    public static Dictionary<string, byte[]> Keys(byte[] bytes, string path)
    {
        var text = new UTF8Encoding(false, true).GetString(bytes).AsSpan().Trim();
        PublicKeyFile file;
        if (text.StartsWith("-----"))
        {
            if (!PemEncoding.TryFind(text, out var pem) || pem.Location.GetOffsetAndLength(text.Length) != (0, text.Length)
                || !text[pem.Label].SequenceEqual("PUBLIC KEY"))
                throw new InvalidDataException();
            file = new(Path.GetFileNameWithoutExtension(path), Convert.FromBase64String(text[pem.Base64Data].ToString()));
        }
        else
            file = Parse<PublicKeyFile>(bytes);

        if (string.IsNullOrWhiteSpace(file.Kid) || file.Kid.Length > 256 || file.PublicKey.Length is 0 or > 256)
            throw new InvalidDataException();
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(file.PublicKey, out int consumed);
        if (consumed != file.PublicKey.Length || key.ExportParameters(false).Curve.Oid?.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
            throw new InvalidDataException();
        return new() { [file.Kid] = file.PublicKey };
    }
}
