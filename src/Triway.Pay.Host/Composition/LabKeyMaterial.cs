using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;

namespace Triway.Pay.Host;

internal sealed record LabKeyMaterial(byte[] AuditKey, byte[] KeyEncryptionKey, string KeyEncryptionKeyId)
{
    private const string AuditSetting = "Lab:AuditKey";
    private const string KekSetting = "Lab:WebhookKek";
    private const string KekIdSetting = "Lab:WebhookKekId";

    public static LabKeyMaterial? Read(IConfiguration configuration, RolePlan plan)
    {
        var audit = configuration[AuditSetting];
        var kek = configuration[KekSetting];
        var kekId = configuration[KekIdSetting];
        if (string.IsNullOrEmpty(audit) && string.IsNullOrEmpty(kek) && string.IsNullOrEmpty(kekId))
        {
            if (plan.IsSplit)
                throw new HostConfigurationException($"Os papéis api e worker exigem {AuditSetting}, {KekSetting} e {KekIdSetting}.");
            return null;
        }

        var auditKey = Decode(audit, AuditSetting);
        var kekKey = Decode(kek, KekSetting);
        if (auditKey.AsSpan().SequenceEqual(kekKey))
            throw new HostConfigurationException($"{AuditSetting} e {KekSetting} devem ser chaves diferentes.");
        if (kekId is not { Length: 32 } || !Guid.TryParseExact(kekId, "N", out _))
            throw new HostConfigurationException($"Defina {KekIdSetting} com 32 caracteres hexadecimais.");
        return new LabKeyMaterial(auditKey, kekKey, kekId);
    }

    private static byte[] Decode(string? value, string setting)
    {
        try
        {
            var bytes = Convert.FromBase64String(value ?? "");
            if (bytes.Length == 32)
                return bytes;
            CryptographicOperations.ZeroMemory(bytes);
        }
        catch (FormatException)
        {
        }

        throw new HostConfigurationException($"Defina {setting} com 32 bytes em Base64.");
    }
}
