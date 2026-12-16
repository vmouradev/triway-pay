using System.Security.Cryptography;

namespace Triway.Pay.Modules.Vaep.Tests;

public sealed class SimulationTests : IDisposable
{
    private readonly Clock clock = new();
    private readonly Keys keys = new();
    private readonly MemoryNonceStore store = new(2, 2);
    private readonly MemoryAuditSink audit = new();
    private readonly AuthenticatedIdentity actor = new(Guid.NewGuid(), Guid.NewGuid());
    private readonly Guid state = Guid.NewGuid();
    private VaepPolicy? policy = new(1, 10, 500);
    private bool unavailable;

    private Simulation Engine(AuthenticatedIdentity? identity = null) =>
        new(identity ?? actor, clock, tenant => unavailable ? throw new InvalidOperationException() : policy,
            keys, keys, store, audit);

    private ExecutionIntent Read() => new(actor, Tool.Inspect, new(Count: 3), Guid.NewGuid(),
        Guid.NewGuid(), clock.Now, clock.Now.AddMinutes(1), state);

    private static Approval Approve(ExecutionIntent intent) =>
        new(new(intent.Actor.TenantId, Guid.NewGuid()), intent.Digest);

    [Fact]
    public void WriteRequiresDistinctHumanAndExactDigestAndOnlySimulates()
    {
        var intent = Read() with { Tool = Tool.Propose, Parameters = new(AmountMinor: 500, Currency: Currency.Brl) };
        var engine = Engine();
        Assert.Equal(Decision.RequiresApproval, engine.Issue(intent).Decision.Kind);
        Assert.Equal(Reason.InvalidApproval, engine.Issue(intent, new(actor, intent.Digest)).Decision.Code);
        var approval = Approve(intent);
        Assert.Equal(Reason.InvalidApproval, engine.Issue(intent, approval with
            { Human = new(Guid.NewGuid(), Guid.NewGuid()) }).Decision.Code);
        var changed = intent with { Parameters = intent.Parameters with { AmountMinor = 499 } };
        Assert.Equal(Reason.InvalidApproval, engine.Issue(changed, approval).Decision.Code);
        var receipt = Assert.IsType<AuthorizationReceipt>(engine.Issue(intent, approval).Receipt);
        Assert.True(receipt.Simulation);
        Assert.Equal(approval, receipt.Approval);
        Assert.True(engine.Execute(receipt, intent, state).Switch(_ => true, _ => false));
        Assert.Single(store.Effects(actor.TenantId));
        Assert.Equal(6, audit.For(actor.TenantId).Count);
    }

    [Fact]
    public void BindsEveryFieldAndRejectsTamperingBeforeExpiryOrNonce()
    {
        var i = Read();
        Assert.Equal(i.Digest, (i with { }).Digest);
        var r = Engine().Issue(i).Receipt!;
        foreach (var changed in new[] { r with { Simulation = false }, r with { Nonce = Guid.NewGuid() },
            r with { PolicyVersion = 2 }, r with { Kid = "unknown" }, r with { IntentDigest = Read().Digest },
            r with { ExpiresAt = clock.Now }, r with { Approval = Approve(i) }, r with { Signature = "" },
            r with { Decision = new(Decision.Deny, Reason.StateChanged) } })
            Assert.Equal(Reason.InvalidSignature, Engine().Execute(changed, i, state).Decision.Code);
        Assert.Equal(Reason.IntentMismatch, Engine().Execute(r, i with { IntentId = Guid.NewGuid() }, state).Decision.Code);
        Assert.Equal(Reason.StateChanged, Engine().Execute(r, i, Guid.NewGuid()).Decision.Code);
        Assert.Empty(store.Effects(actor.TenantId));
        Assert.Equal(Decision.Allow, Engine().Execute(r, i, state).Decision.Kind);
        Assert.Equal(Reason.Replay, Engine().Execute(r, i, state).Decision.Code);
    }

    [Fact]
    public void ValidSignatureWithUntrustedKidIsDenied()
    {
        var i = Read();
        keys.Kid = "other";
        var r = Engine().Issue(i).Receipt!;
        Assert.Equal(Reason.UnknownKey, Engine().Execute(r, i, state).Decision.Code);
    }

    [Fact]
    public void ExpiryIsExclusiveAndLifetimeBounded()
    {
        var i = Read();
        Assert.Null(Engine().Issue(i with { ExpiresAt = clock.Now.AddMinutes(6) }).Receipt);
        var r = Engine().Issue(i).Receipt!;
        clock.Now = i.ExpiresAt;
        Assert.Equal(Reason.Expired, Engine().Execute(r, i, state).Decision.Code);
        Assert.Null(Engine().Issue(i).Receipt);
    }

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(1, 0, 1)]
    [InlineData(1, 101, 1)]
    [InlineData(1, 1, -1)]
    public void InvalidConfigurationFailsClosed(int version, int count, long limit) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new VaepPolicy(version, count, limit));

    [Fact]
    public void ClosedSchemasAndDefaultDeny()
    {
        var i = Read();
        Assert.Equal(Reason.UnknownTool, Engine().Issue(i with { Tool = (Tool)99 }).Decision.Code);
        foreach (var p in new Parameters[] { new(), new(0), new(11), new(1, 1, Currency.Brl) })
            Assert.Equal(Reason.InvalidParameters, Engine().Issue(i with { Parameters = p }).Decision.Code);
        foreach (var p in new Parameters[] { new(), new(1), new(null, 1), new(null, 501, Currency.Brl),
            new(null, 0, Currency.Brl), new(null, 1, (Currency)99), new(1, 1, Currency.Brl) })
            Assert.Equal(Reason.InvalidParameters, Engine().Issue(i with { Tool = Tool.Propose, Parameters = p }).Decision.Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingOrThrowingPolicyDeniesAtBothStages(bool throws)
    {
        var i = Read() with { Tool = Tool.Propose, Parameters = new(null, 1, Currency.Brl) };
        var approval = Approve(i);
        var engine = Engine();
        var r = engine.Issue(i, approval).Receipt!;
        unavailable = throws;
        policy = null;
        Assert.Equal(Decision.Deny, engine.Issue(i, approval).Decision.Kind);
        Assert.Equal(Reason.PolicyUnavailable, engine.Execute(r, i, state).Decision.Code);
        Assert.Empty(store.Effects(actor.TenantId));
    }

    [Fact]
    public void RechecksVersionAndCurrentLimits()
    {
        var i = Read();
        var r = Engine().Issue(i).Receipt!;
        policy = new(2, 10, 500);
        Assert.Equal(Reason.PolicyChanged, Engine().Execute(r, i, state).Decision.Code);
        policy = new(1, 2, 500);
        Assert.Equal(Reason.InvalidParameters, Engine().Execute(r, i, state).Decision.Code);
        Assert.Empty(store.Effects(actor.TenantId));
    }

    [Fact]
    public async Task ExactlyOneConcurrentConsumption()
    {
        var i = Read();
        var r = Engine().Issue(i).Receipt!;
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            Task.Run(() => Engine().Execute(r, i, state).Decision)));
        Assert.Single(results, x => x.Kind == Decision.Allow);
        Assert.Single(results, x => x.Code == Reason.Replay);
        Assert.Single(store.Effects(actor.TenantId));
        Assert.Equal(3, audit.For(actor.TenantId).Count);
    }

    [Fact]
    public void AuthenticatedScopeAndStoreKeysIncludeTenant()
    {
        var i = Read();
        var other = new AuthenticatedIdentity(Guid.NewGuid(), actor.RequesterId);
        var j = i with { Actor = other };
        var r = Engine().Issue(i).Receipt!;
        Assert.Null(Engine(other).Issue(i).Receipt);
        Assert.Equal(Reason.IdentityMismatch, Engine(other).Execute(r, i, state).Decision.Code);
        Assert.Equal(Reason.IdentityMismatch, Engine(new(actor.TenantId, Guid.NewGuid())).Execute(r, i, state).Decision.Code);
        Assert.Equal(Decision.Allow, Engine().Execute(r, i, state).Decision.Kind);
        Assert.Empty(store.Effects(other.TenantId));
        Assert.Equal(Decision.Allow, Engine(other).Execute(Engine(other).Issue(j).Receipt!, j, state).Decision.Kind);
        Assert.Equal(j.Digest, Assert.Single(store.Effects(other.TenantId)).IntentDigest);
        Assert.Equal(i.Digest, Assert.Single(store.Effects(actor.TenantId)).IntentDigest);
        Assert.All(audit.For(other.TenantId), entry => Assert.Equal(other.TenantId, entry.TenantId));
    }

    [Fact]
    public void CapacityCannotEvictLiveNonces()
    {
        var intents = new[] { Read(), Read(), Read() };
        var receipts = intents.Select(i => Engine().Issue(i).Receipt!).ToArray();
        for (int n = 0; n < 2; n++)
            Assert.Equal(Decision.Allow, Engine().Execute(receipts[n], intents[n], state).Decision.Kind);
        Assert.Equal(Reason.Capacity, Engine().Execute(receipts[2], intents[2], state).Decision.Code);
        Assert.Equal(Reason.Replay, Engine().Execute(receipts[0], intents[0], state).Decision.Code);
    }

    [Fact]
    public void CanonicalV1MatchesIndependentLittleEndianVector()
    {
        static Guid Id(char c) => Guid.ParseExact(new string(c, 32), "N");
        var i = new ExecutionIntent(new(Id('1'), Id('2')), Tool.Inspect, new(Count: 3),
            Id('3'), Id('4'), DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddMinutes(1), Id('5'));
        Assert.Equal("E1A476638B607EDAC4DCD942F42E8024835264E267788ABD17F65CD6A4F180B7", i.Digest);
        Assert.NotEqual(i.Digest, (i with { StateFingerprint = Id('6') }).Digest);
        Assert.NotEqual(i.Digest, (i with { Parameters = new(3, 0) }).Digest);
    }

    [Fact]
    public void SigningAndVerificationFailuresDenyAndAreAudited()
    {
        var i = Read();
        var r = Engine().Issue(i).Receipt!;
        keys.Offline = true;
        Assert.Equal(Reason.SigningFailed, Engine().Issue(i).Decision.Code);
        Assert.Equal(Reason.InvalidSignature, Engine().Execute(r, i, state).Decision.Code);
        Assert.Empty(store.Effects(actor.TenantId));
        Assert.Equal(3, audit.For(actor.TenantId).Count);
    }

    [Fact]
    public void WrongPublicKeyAndMalformedMetadataNeverVerify()
    {
        var i = Read();
        var r = Engine().Issue(i).Receipt!;
        using var other = new Keys();
        other.Sign(actor.TenantId, [1]);
        Assert.Equal(Reason.InvalidSignature, OfflineVerifier.Check(r, other));
        Assert.Null(OfflineVerifier.Check(r, keys));
        Assert.Equal(Reason.InvalidSignature, OfflineVerifier.Check(r with { Algorithm = "none" }, keys));
        Assert.Equal(Reason.InvalidSignature, OfflineVerifier.Check(r with { Kid = new string('x', 65) }, keys));
        Assert.Equal(Reason.InvalidSignature, OfflineVerifier.Check(r with { Signature = new string('0', 128) }, keys));
    }

    [Fact]
    public void TenantDoesNotReceiveForeignIntentIdentifiersInAudit()
    {
        var i = Read();
        var other = new AuthenticatedIdentity(Guid.NewGuid(), Guid.NewGuid());
        Engine(other).Execute(Engine().Issue(i).Receipt!, i, state);
        Assert.Equal(Guid.Empty, Assert.Single(audit.For(other.TenantId)).IntentId);
    }

    internal sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal sealed class Keys : IReceiptSigner, IReceiptVerifier, IDisposable
    {
        private readonly Dictionary<Guid, ECDsa> keys = new();
        public bool Offline { get; set; }
        public string Kid { get; set; } = "test";
        public string Algorithm => "ES256";
        public bool IsKnown(Guid tenant, string kid) => keys.ContainsKey(tenant) && kid == "test";
        public byte[] Sign(Guid tenant, ReadOnlySpan<byte> data)
        {
            if (Offline) throw new CryptographicException();
            if (!keys.TryGetValue(tenant, out var key))
                keys.Add(tenant, key = ECDsa.Create(ECCurve.NamedCurves.nistP256));
            return key.SignData(data, HashAlgorithmName.SHA256);
        }
        public bool Verify(Guid tenant, string kid, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
        {
            if (Offline) throw new CryptographicException();
            if (kid != Kid) return false;
            if (!keys.TryGetValue(tenant, out var key)) return false;
            using var verifier = ECDsa.Create(key.ExportParameters(false));
            return verifier.VerifyData(data, signature, HashAlgorithmName.SHA256);
        }
        public void Dispose()
        {
            foreach (var key in keys.Values) key.Dispose();
        }
    }

    public void Dispose() => keys.Dispose();
}
