using System.Text;
using static Triway.Pay.Modules.Audit.VerificationResult;

namespace Triway.Pay.Modules.Audit.Tests;

public sealed class OfflineTests : IDisposable
{
    private readonly DevelopmentSigner _signer = new("k1");
    private readonly Dictionary<string, byte[]> _keys;
    private readonly MerkleTree _tree = new();
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    // HMAC-SHA256 output from RFC 4231, case 1.
    private static readonly AuditEvent Event = new("log", "opaque", 1, "id", "test", 1, Now,
        "b0344c61d8db38535ca8afceaf0bf12b881dc200c9833da726e9376c2e32cff7");
    private readonly byte[] _data = Event.Encode();

    public OfflineTests()
    {
        _keys = new() { ["k1"] = _signer.PublicKey };
        _tree.Append(_data);
        _tree.Append((Event with { Seq = 2, EventId = "second" }).Encode());
    }

    public void Dispose() => _signer.Dispose();

    private Checkpoint Signed(int size = 2, int seconds = 0) =>
        Checkpoint.Create("log", size, _tree.Root(size), Now.AddSeconds(seconds), _signer);

    private VerificationResult Verify(Checkpoint current, Checkpoint? previous = null, Proof? consistency = null) =>
        OfflineVerifier.Verify(_data, _tree.Inclusion(0, current.Size), current, _keys, previous, consistency);

    [Fact]
    public void ExactUtf8AndMinimalEscapes()
    {
        // Escapes are RFC 8785 minimal; identifiers themselves are restricted to opaque tokens.
        Assert.Equal("\"é😀<>&/\\n\\b\\f\\r\\t\\u000b\\\"\\\\\"", Canonical.Quote("é😀<>&/\n\b\f\r\t\u000b\"\\"));
        var value = Event with { Type = "payment.captured:v1" };
        string expected = """
            {"contentCommitment":"b0344c61d8db38535ca8afceaf0bf12b881dc200c9833da726e9376c2e32cff7","eventId":"id","formatVersion":1,"logId":"log","occurredAt":"1970-01-01T00:00:00.0000000Z","schemaVersion":1,"seq":1,"tenant":"opaque","type":"payment.captured:v1"}
            """;
        Assert.Equal(Encoding.UTF8.GetBytes(expected), value.Encode());
        Assert.Throws<ArgumentException>(() => (Event with { Tenant = "\ud800" }).Encode());
        Assert.Throws<ArgumentException>(() => (Event with { Type = "cpf 123.456.789-09" }).Encode());
        Assert.Throws<ArgumentException>(() => (Event with { EventId = "a/b" }).Encode());
        Assert.Throws<ArgumentException>(() => (Event with { LogId = new string('a', 257) }).Encode());
        Assert.Throws<ArgumentException>(() => (Event with { Seq = 9007199254740992 }).Encode());
        Assert.Throws<ArgumentException>(() => (Event with { OccurredAt = Now.ToOffset(TimeSpan.FromHours(1)) }).Encode());
        Assert.Throws<ArgumentException>(() => (Event with { ContentCommitment = "bad" }).Encode());
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("1e0")]
    [InlineData("-1")]
    [InlineData("1,\"seq\":1")]
    [InlineData("1,\"extra\":1")]
    [InlineData("null")]
    [InlineData(" 1")]
    public void NonCanonicalOrUnsupported(string seq)
    {
        var invalid = Encoding.UTF8.GetString(_data).Replace("\"seq\":1", "\"seq\":" + seq);
        Assert.Equal(InvalidEventEncoding, OfflineVerifier.Verify(Encoding.UTF8.GetBytes(invalid),
            _tree.Inclusion(0, 2), Signed(), _keys));
    }

    [Fact]
    public void ProofWireFormatIsStrict()
    {
        var proof = _tree.Inclusion(0, 1);
        Assert.Equal("""{"formatVersion":1,"kind":"inclusion","nodes":[],"position":0,"size":1}""",
            Encoding.UTF8.GetString(proof.Encode()));
        Assert.True(Proof.TryRead(_tree.Consistency(1, 2).Encode(), out var parsed));
        Assert.Equal(Valid, Verify(Signed(), Signed(1), parsed));
        Assert.False(Proof.TryRead([.. proof.Encode(), 32], out _));
    }

    [Fact]
    public void SignatureRequiresExactContextAndP1363()
    {
        var cp = Signed();
        string body = $$"""{"algorithm":"ECDSA-P256-SHA256-P1363","formatVersion":1,"keyId":"k1","logId":"log","root":"{{cp.Root}}","size":2,"time":"1970-01-01T00:00:00.0000000Z"}""";
        var bare = _signer.Sign(Encoding.UTF8.GetBytes(body));
        Assert.Equal(SignatureInvalid, Verify(cp with { Signature = Convert.ToBase64String(bare) }));
        var contextual = _signer.Sign(Encoding.UTF8.GetBytes("Triway.Pay.Audit.Checkpoint.v1\0" + body));
        Assert.Equal(64, contextual.Length);
        Assert.Equal(Valid, Verify(cp with { Signature = Convert.ToBase64String(contextual) }));
    }

    [Fact]
    public void RejectsMalformedWireValuesBeforeTrustingProofs()
    {
        var cp = Signed();
        var proof = _tree.Inclusion(0, 2);
        var json = Encoding.UTF8.GetString(_data);
        foreach (var text in new[] { @"\ud800", @"\udc00", @"\u006fpaque", new string('a', 257) })
            Assert.Equal(InvalidEventEncoding, OfflineVerifier.Verify(
                Encoding.UTF8.GetBytes(json.Replace("opaque", text)), proof, cp, _keys));
        var wire = Encoding.UTF8.GetString(proof.Encode());
        foreach (var nodes in new[] { "null", "[null]", "[1]", "[[]]", @"[""\ud800""]" })
            Assert.False(Proof.TryRead(Encoding.UTF8.GetBytes(wire.Replace($"[\"{proof.Nodes[0]}\"]", nodes)), out _));
        Assert.False(Proof.TryRead(Encoding.UTF8.GetBytes(wire.Replace("Version\":1", "Version\":2")), out _));
        Assert.Equal(SignatureInvalid, Verify(cp with { FormatVersion = 2 }));
        Assert.Equal(SignatureInvalid, Verify(cp with { Signature = Convert.ToBase64String(new byte[64]) }));
    }

    [Fact]
    public void AuthenticatesBodyAndKey()
    {
        var cp = Signed();
        Assert.Equal(Valid, Verify(cp));
        Assert.Equal(UnknownKey, Verify(cp with { KeyId = "missing" }));
        Assert.Equal(SignatureInvalid, Verify(cp with { Root = _tree.Root(1) }));
        Assert.Equal(SignatureInvalid, Verify(cp with { Size = 1 }));
        Assert.Equal(SignatureInvalid, Verify(cp with { Time = Now.AddSeconds(1) }));
        Assert.Equal(SignatureInvalid, Verify(cp with { Algorithm = "other" }));
        Assert.Equal(SignatureInvalid, Verify(cp with { Signature = "!" }));
        Assert.Equal(LogMismatch, Verify(Checkpoint.Create("other", 2, cp.Root, Now, _signer)));
        using var wrong = new DevelopmentSigner("k1");
        _keys["k1"] = wrong.PublicKey;
        Assert.Equal(SignatureInvalid, Verify(cp));
        _keys["k1"] = [1, 2];
        Assert.Equal(SignatureInvalid, Verify(cp));
    }

    [Fact]
    public void RejectsSignedRollbackMissingProofAndSplitViews()
    {
        Assert.Equal(CheckpointRollback, Verify(Signed(1, 1), Signed(), _tree.Consistency(1, 2)));
        Assert.Equal(CheckpointRollback, Verify(Signed(), Signed(1, 1), _tree.Consistency(1, 2)));
        Assert.Equal(ConsistencyFailed, Verify(Signed(), Signed(1)));
        var reordered = new MerkleTree();
        reordered.Append((Event with { Seq = 2, EventId = "second" }).Encode());
        reordered.Append(_data);
        var fork = Checkpoint.Create("log", 2, reordered.Root(2), Now, _signer);
        Assert.Equal(ConsistencyFailed, Verify(Signed(), fork, _tree.Consistency(2, 2)));
        Assert.False(reordered.Inclusion(1, 2).VerifyInclusion(_data, Signed().Root));
        Assert.False(_tree.Inclusion(0, 1).VerifyInclusion(_data, Signed().Root));
        Assert.Equal(InclusionFailed, OfflineVerifier.Verify(_data, _tree.Inclusion(0, 1), Signed(), _keys));
        var altered = (Event with { ContentCommitment = Vector.Rows[1].Root }).Encode();
        Assert.Equal(InclusionFailed, OfflineVerifier.Verify(altered, _tree.Inclusion(0, 2), Signed(), _keys));
    }

    [Fact]
    public void BoundedMalformedInputsNeverThrow()
    {
        var random = new Random(42);
        var proof = _tree.Inclusion(0, 2);
        var bytes = proof.Encode();
        var cp = Signed();
        for (int i = 0; i < _data.Length; i++)
        {
            byte[] noise = new byte[i];
            random.NextBytes(noise);
            Assert.Equal(InvalidEventEncoding, OfflineVerifier.Verify(noise, proof, cp, _keys));
            Assert.Equal(InvalidEventEncoding, OfflineVerifier.Verify(_data[..i], proof, cp, _keys));
            Assert.False(Proof.TryRead(noise, out _));
            Assert.False(Proof.TryRead(bytes[..(i % bytes.Length)], out _));
        }
        Assert.Equal(InclusionFailed, OfflineVerifier.Verify(_data, proof with { Nodes = default }, cp, _keys));
        Assert.Equal(SignatureInvalid, Verify(cp with { KeyId = null! }));
    }
}
