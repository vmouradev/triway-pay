using Triway.Pay.Modules.Webhooks.Domain;

namespace Triway.Pay.Modules.Webhooks.Application;

public interface IWebhookAdministration
{
    bool CanIssueSecrets { get; }
    Task<IReadOnlyList<EndpointSummary>> ListAsync(Guid tenant, CancellationToken ct);
    Task<EndpointSummary?> FindAsync(Guid tenant, Guid id, CancellationToken ct);
    Task<EnableEndpointResult> EnableAsync(Guid tenant, Guid id, CancellationToken ct);
    Task<CreateEndpointResult> CreateAsync(Guid tenant, string? url, string[]? eventTypes, CancellationToken ct);
    Task<RotateSecretResult> RotateAsync(Guid tenant, Guid id, CancellationToken ct);
    Task<RetireSecretOutcome> RetireAsync(Guid tenant, Guid id, string keyId, RetirementRequest mode, CancellationToken ct);
}

public enum CreateEndpointOutcome { Created, InvalidRequest, Unavailable, LimitReached, Conflict, Failed }
public enum RotateSecretOutcome { Rotated, NotFound, Unavailable, Conflict, Failed }
public enum RetireSecretOutcome { Retired, NotFound, Unavailable, Conflict, Expired }

public sealed record EndpointSummary(Guid Id, string Url, IReadOnlyList<string> EventTypes, bool Enabled,
    DateTimeOffset? DisabledAt, string? DisabledReason);

public sealed record EnableEndpointResult
{
    private EnableEndpointResult(EndpointSummary? endpoint) => Endpoint = endpoint;
    public EndpointSummary? Endpoint { get; }
    public static EnableEndpointResult Enabled(EndpointSummary endpoint) => new(endpoint);
    public static EnableEndpointResult NotFound { get; } = new(endpoint: null);
}

public sealed record CreateEndpointResult
{
    private CreateEndpointResult(CreateEndpointOutcome outcome, EndpointSummary? endpoint = null, EndpointSecret? secret = null) =>
        (Outcome, Endpoint, Secret) = (outcome, endpoint, secret);

    public CreateEndpointOutcome Outcome { get; }
    public EndpointSummary? Endpoint { get; }
    public EndpointSecret? Secret { get; }
    public static CreateEndpointResult Created(EndpointSummary endpoint, EndpointSecret secret) =>
        new(CreateEndpointOutcome.Created, endpoint, secret);
    public static CreateEndpointResult InvalidRequest { get; } = new(CreateEndpointOutcome.InvalidRequest);
    public static CreateEndpointResult Unavailable { get; } = new(CreateEndpointOutcome.Unavailable);
    public static CreateEndpointResult LimitReached { get; } = new(CreateEndpointOutcome.LimitReached);
    public static CreateEndpointResult Conflict { get; } = new(CreateEndpointOutcome.Conflict);
    public static CreateEndpointResult Failed { get; } = new(CreateEndpointOutcome.Failed);
    public override string ToString() => Outcome.ToString();
}

public sealed record RotateSecretResult
{
    private RotateSecretResult(RotateSecretOutcome outcome, EndpointSecret? secret = null) =>
        (Outcome, Secret) = (outcome, secret);

    public RotateSecretOutcome Outcome { get; }
    public EndpointSecret? Secret { get; }
    public static RotateSecretResult Rotated(EndpointSecret secret) => new(RotateSecretOutcome.Rotated, secret);
    public static RotateSecretResult NotFound { get; } = new(RotateSecretOutcome.NotFound);
    public static RotateSecretResult Unavailable { get; } = new(RotateSecretOutcome.Unavailable);
    public static RotateSecretResult Conflict { get; } = new(RotateSecretOutcome.Conflict);
    public static RotateSecretResult Failed { get; } = new(RotateSecretOutcome.Failed);
    public override string ToString() => Outcome.ToString();
}

public sealed record EndpointSecret(string KeyId, string Value)
{
    public override string ToString() => "[REDACTED]";
}
