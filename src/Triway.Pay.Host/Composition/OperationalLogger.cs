using Triway.Pay.Modules.Webhooks.Application;
using Microsoft.Extensions.Logging;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Host;

internal sealed class OperationalLogger(ILogger<OperationalLogger> logger) : IOperationalLog
{
    public void Error(string eventName, IReadOnlyDictionary<string, string> fields)
    {
        var safe = OperationalLogExtensions.SanitizeFields(fields,
            eventName == WebhookEndpointDisabled.LogEvent ? WebhookEndpointDisabled.AllowsLogField : null);
        logger.LogError("{EventName} {Fields}", eventName,
            string.Join(" ", safe.Select(pair => $"{pair.Key}={pair.Value}")));
    }
}
