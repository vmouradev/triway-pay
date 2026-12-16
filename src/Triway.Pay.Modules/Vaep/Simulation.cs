namespace Triway.Pay.Modules.Vaep;

public sealed class Simulation(AuthenticatedIdentity actor, TimeProvider clock, Func<Guid, VaepPolicy?> current,
    IReceiptSigner signer, IReceiptVerifier verifier, INonceStore store, IVaepAuditSink audit)
{
    public IssueResult Issue(ExecutionIntent intent, Approval? approval = null)
    {
        var now = clock.GetUtcNow();
        var result = IssueCore(intent, approval, now);
        Record(intent, now, false, result.Decision);
        return result;
    }

    private IssueResult IssueCore(ExecutionIntent intent, Approval? approval, DateTimeOffset now)
    {
        if (ValidateIntent(intent, now) is { } error) return new(PolicyDecision.Deny(error));
        var decision = Evaluate(intent, approval, null, out var version);
        if (decision != PolicyDecision.Allowed) return new(decision);

        try
        {
            var receipt = new AuthorizationReceipt(actor, intent.Digest, version, decision, approval, intent.Nonce,
                now, intent.ExpiresAt, true, signer.Kid, signer.Algorithm, "");
            if (!OfflineVerifier.ValidMetadata(receipt)) return new(PolicyDecision.Deny(Reason.SigningFailed));
            var signature = signer.Sign(actor.TenantId, Canonical.Payload(receipt));
            if (signature is not { Length: 64 }) return new(PolicyDecision.Deny(Reason.SigningFailed));
            return new(decision, receipt with { Signature = Convert.ToHexString(signature) });
        }
        catch (Exception)
        {
            return new(PolicyDecision.Deny(Reason.SigningFailed));
        }
    }

    public ExecutionResult Execute(AuthorizationReceipt receipt, ExecutionIntent intent, Guid state)
    {
        var now = clock.GetUtcNow();
        var result = ExecuteCore(receipt, intent, state, now);
        Record(intent, now, true, result.Decision);
        return result;
    }

    private ExecutionResult ExecuteCore(AuthorizationReceipt receipt, ExecutionIntent intent, Guid state, DateTimeOffset now)
    {
        static ExecutionResult Deny(Reason reason) => new(PolicyDecision.Deny(reason));

        if (OfflineVerifier.Check(receipt, verifier) is { } failure) return Deny(failure);
        if (receipt.IssuedAt > now || receipt.ExpiresAt <= now) return Deny(Reason.Expired);
        if (!receipt.Simulation || receipt.Decision != PolicyDecision.Allowed ||
            receipt.IntentDigest != intent.Digest || receipt.Nonce != intent.Nonce ||
            receipt.IssuedAt < intent.RequestedAt || receipt.ExpiresAt != intent.ExpiresAt)
            return Deny(Reason.IntentMismatch);

        try
        {
            if (store.Used(actor.TenantId, receipt.Nonce)) return Deny(Reason.Replay);
        }
        catch (Exception)
        {
            return Deny(Reason.StoreUnavailable);
        }

        if (receipt.Actor != actor) return Deny(Reason.IdentityMismatch);
        if (ValidateIntent(intent, now) is { } error) return Deny(error);
        var decision = Evaluate(intent, receipt.Approval, receipt.PolicyVersion, out _);
        if (decision != PolicyDecision.Allowed) return Deny(decision.Code);
        if (state != intent.StateFingerprint) return Deny(Reason.StateChanged);

        var effect = new SimulatedEffect(actor.TenantId, receipt.Nonce, receipt.IntentDigest);
        try
        {
            return store.TryRecord(effect) is { } rejection ? Deny(rejection) : new(decision, effect);
        }
        catch (Exception)
        {
            return Deny(Reason.StoreUnavailable);
        }
    }

    private void Record(ExecutionIntent intent, DateTimeOffset now, bool execution, PolicyDecision decision)
    {
        try
        {
            var id = intent?.Actor == actor ? intent.IntentId : Guid.Empty;
            audit.Record(new(actor.TenantId, actor.RequesterId, id, now, execution, decision));
        }
        catch (Exception)
        {
            // shortcut: falha do sink nao altera a decisao ja tomada; sink duravel e fail-closed fica para a integracao.
        }
    }

    private Reason? ValidateIntent(ExecutionIntent intent, DateTimeOffset now)
    {
        if (!actor.Valid || intent.Actor != actor) return Reason.IdentityMismatch;
        if (intent.IntentId == Guid.Empty || intent.Nonce == Guid.Empty || intent.StateFingerprint == Guid.Empty ||
            intent.RequestedAt > now || intent.ExpiresAt - intent.RequestedAt > TimeSpan.FromMinutes(5))
            return Reason.InvalidIntent;
        return intent.ExpiresAt <= now ? Reason.Expired : null;
    }

    private PolicyDecision Evaluate(ExecutionIntent intent, Approval? approval, int? expected, out int version)
    {
        version = 0;
        try
        {
            var policy = current(actor.TenantId);
            if (policy == null) return PolicyDecision.Deny(Reason.PolicyUnavailable);
            version = policy.Version;
            if (expected.HasValue && version != expected) return PolicyDecision.Deny(Reason.PolicyChanged);
            return policy.Evaluate(intent, approval);
        }
        catch (Exception)
        {
            return PolicyDecision.Deny(Reason.PolicyUnavailable);
        }
    }
}
