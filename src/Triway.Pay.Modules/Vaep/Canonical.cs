using System.Security.Cryptography;

namespace Triway.Pay.Modules.Vaep;

internal static class Canonical
{
    internal static string Digest(ExecutionIntent i)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("vaep.intent.v1");
        WriteActor(writer, i.Actor);
        writer.Write((int)i.Tool);
        writer.Write(i.Parameters.Count.HasValue);
        writer.Write(i.Parameters.Count.GetValueOrDefault());
        writer.Write(i.Parameters.AmountMinor.HasValue);
        writer.Write(i.Parameters.AmountMinor.GetValueOrDefault());
        writer.Write(i.Parameters.Currency.HasValue);
        writer.Write((int)i.Parameters.Currency.GetValueOrDefault());
        writer.Write(i.IntentId.ToString("N"));
        writer.Write(i.Nonce.ToString("N"));
        writer.Write(i.RequestedAt.UtcTicks);
        writer.Write(i.ExpiresAt.UtcTicks);
        writer.Write(i.StateFingerprint.ToString("N"));
        return Convert.ToHexString(SHA256.HashData(stream.ToArray()));
    }

    internal static byte[] Payload(AuthorizationReceipt r)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("vaep.simulation.v1");
        WriteActor(writer, r.Actor);
        writer.Write(r.IntentDigest);
        writer.Write(r.PolicyVersion);
        writer.Write((int)r.Decision.Kind);
        writer.Write((int)r.Decision.Code);
        writer.Write(r.Approval != null);
        if (r.Approval is { } approval)
        {
            WriteActor(writer, approval.Human);
            writer.Write(approval.IntentDigest);
        }
        writer.Write(r.Nonce.ToString("N"));
        writer.Write(r.IssuedAt.UtcTicks);
        writer.Write(r.ExpiresAt.UtcTicks);
        writer.Write(r.Simulation);
        writer.Write(r.Kid);
        writer.Write(r.Algorithm);
        return stream.ToArray();
    }

    private static void WriteActor(BinaryWriter writer, AuthenticatedIdentity actor)
    {
        writer.Write(actor.TenantId.ToString("N"));
        writer.Write(actor.RequesterId.ToString("N"));
    }
}
