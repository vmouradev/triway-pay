namespace Triway.Pay.Modules.Vaep;

public enum Tool { Inspect = 1, Propose = 2 }
public enum Currency { Brl = 1 }
public enum Decision { Deny = 0, RequiresApproval = 1, Allow = 2 }
public enum Reason
{
    InvalidIntent = 0, UnknownTool = 1, InvalidParameters = 2, PolicyUnavailable = 3,
    ApprovalRequired = 4, InvalidApproval = 5, SimulationOnly = 6, IdentityMismatch = 7,
    InvalidSignature = 8, UnknownKey = 9, Expired = 10, IntentMismatch = 11, Replay = 12,
    PolicyChanged = 13, StateChanged = 14, Capacity = 15, SigningFailed = 16, StoreUnavailable = 17
}

public readonly record struct AuthenticatedIdentity(Guid TenantId, Guid RequesterId)
{
    internal bool Valid => TenantId != Guid.Empty && RequesterId != Guid.Empty;
}

public readonly record struct Parameters(int? Count = null, long? AmountMinor = null, Currency? Currency = null);

public sealed record ExecutionIntent(AuthenticatedIdentity Actor, Tool Tool, Parameters Parameters,
    Guid IntentId, Guid Nonce, DateTimeOffset RequestedAt, DateTimeOffset ExpiresAt, Guid StateFingerprint)
{
    public string Digest => Canonical.Digest(this);
}

public sealed record Approval(AuthenticatedIdentity Human, string IntentDigest);

public readonly record struct PolicyDecision(Decision Kind, Reason Code)
{
    internal static PolicyDecision Deny(Reason reason) => new(Decision.Deny, reason);
    internal static PolicyDecision Allowed => new(Decision.Allow, Reason.SimulationOnly);
}

public sealed record AuthorizationReceipt(AuthenticatedIdentity Actor, string IntentDigest, int PolicyVersion,
    PolicyDecision Decision, Approval? Approval, Guid Nonce, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt,
    bool Simulation, string Kid, string Algorithm, string Signature);

public sealed record IssueResult(PolicyDecision Decision, AuthorizationReceipt? Receipt = null);
public sealed record SimulatedEffect(Guid TenantId, Guid Nonce, string IntentDigest);

public sealed class ExecutionResult
{
    public PolicyDecision Decision { get; }
    private readonly SimulatedEffect? effect;

    internal ExecutionResult(PolicyDecision decision, SimulatedEffect? effect = null) =>
        (Decision, this.effect) = (decision, effect);

    public T Switch<T>(Func<SimulatedEffect, T> simulated, Func<Reason, T> denied) =>
        (effect is not null) switch
        {
            true => simulated(effect),
            false => denied(Decision.Code)
        };
}

public interface IReceiptSigner
{
    string Kid { get; }
    string Algorithm { get; }
    byte[] Sign(Guid tenant, ReadOnlySpan<byte> data);
}

public interface IReceiptVerifier
{
    string Algorithm { get; }
    bool Verify(Guid tenant, string kid, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature);
    bool IsKnown(Guid tenant, string kid);
}
