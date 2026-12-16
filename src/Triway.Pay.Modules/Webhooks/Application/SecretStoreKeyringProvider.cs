namespace Triway.Pay.Modules.Webhooks.Application;

public sealed class SecretStoreKeyringProvider(IWebhookSecretStore store) : IWebhookKeyringProvider
{
    public async Task<IWebhookKeyring?> GetAsync(Guid tenantId, Guid endpointId,
        CancellationToken cancellationToken = default)
    {
        var keys = await store.ListValidKeysAsync(tenantId, endpointId, cancellationToken);
        return keys.Length == 0 ? null : new Snapshot(keys.ToArray());
    }

    private sealed class Snapshot(WebhookKey[] keys) : IWebhookKeyring
    {
        public WebhookKey GetCurrentSigningKey() => keys[0];
        public WebhookKey? FindVerificationKey(string keyId) => Array.Find(keys, key => key.KeyId == keyId);
    }
}
