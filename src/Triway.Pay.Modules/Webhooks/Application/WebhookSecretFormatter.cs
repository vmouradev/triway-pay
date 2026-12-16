using System.Buffers.Text;
using System.Security.Cryptography;

namespace Triway.Pay.Modules.Webhooks.Application;

internal static class WebhookSecretFormatter
{
    internal static EndpointSecret Encode(IssuedWebhookSecret issued)
    {
        var bytes = issued.TakeSecret();
        try
        {
            return new(issued.KeyId, "whsec_" + Base64Url.EncodeToString(bytes));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
