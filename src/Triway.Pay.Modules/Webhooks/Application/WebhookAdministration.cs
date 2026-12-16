using Triway.Pay.Modules.Webhooks.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Webhooks.Application;

public sealed class WebhookAdministration(IWebhookEndpointStore endpoints, DestinationPolicy policy,
    TimeProvider clock, IWebhookSecretStore? secrets = null, IOperationalLog? log = null) : IWebhookAdministration
{
    private const int TenantLimit = 20;
    public bool CanIssueSecrets => secrets != null;

    public async Task<IReadOnlyList<EndpointSummary>> ListAsync(Guid tenant, CancellationToken ct) =>
        (await endpoints.ListAsync(tenant, ct)).Where(row => row.TenantId == tenant).Select(Summary).ToArray();

    public async Task<EndpointSummary?> FindAsync(Guid tenant, Guid id, CancellationToken ct)
    {
        var row = await endpoints.FindAsync(tenant, id, ct);
        return row?.TenantId == tenant && row.Id == id ? Summary(row) : null;
    }

    public async Task<EnableEndpointResult> EnableAsync(Guid tenant, Guid id, CancellationToken ct)
    {
        var row = await endpoints.EnableAsync(tenant, id, ct);
        return row?.TenantId == tenant && row.Id == id
            ? EnableEndpointResult.Enabled(Summary(row)) : EnableEndpointResult.NotFound;
    }

    public async Task<CreateEndpointResult> CreateAsync(Guid tenant, string? url, string[]? eventTypes, CancellationToken ct)
    {
        if (secrets == null)
            return CreateEndpointResult.Unavailable;
        if (url == null || eventTypes == null || !policy.AllowsRegistration(url))
            return CreateEndpointResult.InvalidRequest;

        WebhookEndpoint endpoint;
        try
        {
            endpoint = WebhookEndpoint.Restore(Guid.NewGuid(), tenant, url, eventTypes, true, clock.GetUtcNow());
        }
        catch (ArgumentException)
        {
            return CreateEndpointResult.InvalidRequest;
        }

        if (!await endpoints.TryAddAsync(endpoint, TenantLimit, ct))
            return CreateEndpointResult.LimitReached;

        try
        {
            using var issued = await secrets.CreateAsync(tenant, endpoint.Id, ct);
            var secret = WebhookSecretFormatter.Encode(issued);
            Log("webhook.endpoint.created", tenant, endpoint.Id, issued.KeyId);
            return CreateEndpointResult.Created(Summary(endpoint), secret);
        }
        catch (WebhookSecretLimitException)
        {
            Log("webhook.secret.limit_reached", tenant, endpoint.Id);
            return CreateEndpointResult.Conflict;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log("webhook.secret.issue_failed", tenant, endpoint.Id);
            return CreateEndpointResult.Failed;
        }
    }

    public async Task<RotateSecretResult> RotateAsync(Guid tenant, Guid id, CancellationToken ct)
    {
        if (secrets == null)
            return RotateSecretResult.Unavailable;
        if (await FindAsync(tenant, id, ct) == null)
            return RotateSecretResult.NotFound;

        try
        {
            using var issued = await secrets.HasValidKeyAsync(tenant, id, null, ct)
                ? await secrets.RotateAsync(tenant, id, ct)
                : await secrets.CreateAsync(tenant, id, ct);
            var secret = WebhookSecretFormatter.Encode(issued);
            Log("webhook.secret.rotated", tenant, id, issued.KeyId);
            return RotateSecretResult.Rotated(secret);
        }
        catch (WebhookSecretLimitException)
        {
            Log("webhook.secret.limit_reached", tenant, id);
            return RotateSecretResult.Conflict;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log("webhook.secret.issue_failed", tenant, id);
            return RotateSecretResult.Failed;
        }
    }

    public async Task<RetireSecretOutcome> RetireAsync(Guid tenant, Guid id, string keyId, RetirementRequest mode, CancellationToken ct)
    {
        if (secrets == null)
            return RetireSecretOutcome.Unavailable;
        if (await FindAsync(tenant, id, ct) == null)
            return RetireSecretOutcome.NotFound;
        var outcome = await secrets.RetireAsync(tenant, id, keyId, mode, ct);
        if (outcome == RetireSecretOutcome.Retired)
            Log("webhook.secret.retired", tenant, id, keyId, mode);
        return outcome;
    }

    private void Log(string name, Guid tenant, Guid id, string? keyId = null, RetirementRequest? mode = null)
    {
        var fields = new Dictionary<string, string> { ["tenantId"] = tenant.ToString(), ["endpointId"] = id.ToString() };
        if (keyId != null)
            fields["keyId"] = keyId;
        if (mode.HasValue)
            fields["retiredMode"] = mode.Value.ToString();
        log?.TryError(name, null, fields);
    }

    private static EndpointSummary Summary(WebhookEndpoint endpoint) =>
        new(endpoint.Id, endpoint.Url, endpoint.EventTypes, endpoint.Enabled, endpoint.DisabledAt, endpoint.DisabledReason);
}
