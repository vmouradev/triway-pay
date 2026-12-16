namespace Triway.Pay.Modules.Webhooks.Application;

public interface IWebhookKeyring
{
    WebhookKey GetCurrentSigningKey();

    // Resolve by exact key ID within this keyring's scope. Return the current key or the
    // previous key during its rotation window, and null once a key is retired or revoked.
    WebhookKey? FindVerificationKey(string keyId);
}
