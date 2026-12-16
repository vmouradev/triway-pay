using System.Security.Cryptography;
using System.Text.Json;
using Triway.Pay.AuditVerify;

namespace Triway.Pay.Modules.Audit.Tests;

public sealed class VerifyCommandTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    private readonly DevelopmentSigner signer = new("test");
    private readonly MerkleTree tree = new();
    private readonly Guid id = Guid.NewGuid();
    private readonly AuditEvent audit;
    private readonly Checkpoint current;
    private readonly string[] args;
    private string PathOf(string name) => Path.Combine(folder.FullName, name);
    private void Write(string name, object value) =>
        File.WriteAllBytes(PathOf(name), JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web));

    public VerifyCommandTests()
    {
        audit = new("log", "private-marker", 1, id.ToString("N"), "test", 1, DateTimeOffset.UnixEpoch, new string('a', 64));
        tree.Append(audit.Encode());
        tree.Append((audit with { Seq = 2, EventId = Guid.NewGuid().ToString("N") }).Encode());
        current = Signed(2);
        Envelope();
        File.WriteAllBytes(PathOf("event"), audit.Encode());
        Write("key", new { kid = signer.KeyId, publicKey = signer.PublicKey });
        args = ["--proof", PathOf("proof"), "--event", PathOf("event"), "--public-key", PathOf("key")];
    }

    public void Dispose()
    {
        signer.Dispose();
        folder.Delete(true);
    }

    private Checkpoint Signed(int size, string log = "log") =>
        Checkpoint.Create(log, size, tree.Root(size), DateTimeOffset.UnixEpoch, signer);

    private void Envelope(Checkpoint? signed = null, Proof? inclusion = null, Guid? eventId = null, int index = 0,
        byte[]? embedded = null) => Write("proof", new
        {
            formatVersion = 1, eventId = eventId ?? id, leafIndex = index, @event = embedded ?? audit.Encode(),
            proof = inclusion ?? tree.Inclusion(0, 2), checkpoint = signed ?? current
        });

    private void Check(int code, string result, string[]? arguments = null, byte[]? input = null)
    {
        using var output = new StringWriter();
        using var stdin = new MemoryStream(input ?? []);
        Assert.Equal(code, VerifyCommand.Run(arguments ?? args, stdin, output));
        Assert.Equal(result + Environment.NewLine, output.ToString());
    }

    [Fact]
    public void FileAndStdinWithJsonAndPem()
    {
        Check(0, "Valid");
        args[3] = "-";
        args[5] = PathOf("test.pem");
        File.WriteAllText(args[5], PemEncoding.WriteString("PUBLIC KEY", signer.PublicKey));
        Check(0, "Valid", input: audit.Encode());
    }

    [Fact]
    public void EventEncodingAndAlteration()
    {
        File.WriteAllText(args[3], "private-marker");
        Check(10, "InvalidEventEncoding");
        File.WriteAllBytes(args[3], (audit with { Seq = 3 }).Encode());
        Check(11, "InclusionFailed");
    }

    [Fact]
    public void BindsResponseMetadataAndEmbeddedBytes()
    {
        Envelope(eventId: Guid.NewGuid());
        Check(11, "InclusionFailed");
        Envelope(index: 1);
        Check(11, "InclusionFailed");
        Envelope(embedded: [1]);
        Check(11, "InclusionFailed");
    }

    [Fact]
    public void TamperedPathCheckpointAndSignature()
    {
        Envelope(inclusion: tree.Inclusion(0, 2) with { Nodes = [new string('b', 64)] });
        Check(11, "InclusionFailed");
        Envelope(current with { Root = new string('b', 64) });
        Check(12, "SignatureInvalid");
        Envelope(current with { Signature = Convert.ToBase64String(new byte[64]) });
        Check(12, "SignatureInvalid");
    }

    [Fact]
    public void KeyAndLogAreBound()
    {
        Envelope(Signed(2, "other"));
        Check(14, "LogMismatch");
        Envelope();
        Write("key", new { kid = "other", publicKey = signer.PublicKey });
        Check(13, "UnknownKey");
    }

    [Fact]
    public void TrustedHistory()
    {
        Write("previous", Signed(1));
        string[] history = [.. args, "--previous", PathOf("previous")];
        Check(16, "ConsistencyFailed", history);
        history = [.. history, "--consistency", PathOf("path")];
        File.WriteAllBytes(PathOf("path"), tree.Consistency(1, 2).Encode());
        Check(0, "Valid", history);
        File.WriteAllBytes(PathOf("path"), (tree.Consistency(1, 2) with { Nodes = [new string('c', 64)] }).Encode());
        Check(16, "ConsistencyFailed", history);
        Write("previous", current);
        Envelope(Signed(1), tree.Inclusion(0, 1));
        Check(15, "CheckpointRollback", history);
    }

    [Fact]
    public void RejectsBadArgumentsAndJson()
    {
        Check(2, "UsageError", []);
        Check(2, "UsageError", [.. args, "--event", "-"]);
        File.WriteAllText(args[1], "{private-marker");
        Check(3, "InvalidInput");
    }

    [Fact]
    public void RejectsPrivateAndMixedKeys()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        args[5] = PathOf("test.pem");
        File.WriteAllText(args[5], key.ExportPkcs8PrivateKeyPem());
        Check(3, "InvalidInput");
        File.AppendAllText(args[5], "\n" + PemEncoding.WriteString("PUBLIC KEY", signer.PublicKey));
        Check(3, "InvalidInput");
        Write("test.pem", new { kid = "test", publicKey = key.ExportPkcs8PrivateKey() });
        Check(3, "InvalidInput");
    }

    [Fact]
    public void BoundsFileAndStdin()
    {
        using (var file = File.Create(args[1]))
            file.SetLength(16 * 1024 * 1024 + 1);
        Check(4, "InputTooLarge");
        Envelope();
        args[3] = "-";
        Check(4, "InputTooLarge", input: new byte[8193]);
    }

    [Fact]
    public void NoNetworkReferences() =>
        Assert.DoesNotContain(typeof(VerifyCommand).Assembly.GetReferencedAssemblies(),
            reference => reference.Name!.StartsWith("System.Net", StringComparison.Ordinal));
}
