namespace Triway.Pay.Modules.Webhooks.Application;

/// <summary>Endpoint already holds the maximum number of valid keys; retire an old one before rotating.</summary>
public sealed class WebhookSecretLimitException() : Exception("Webhook secret limit reached.");
