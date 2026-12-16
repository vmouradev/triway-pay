namespace Triway.Pay.SharedKernel;

public static class OperationalLogExtensions
{
    private const int MaxFieldLength = 128;

    /// <summary>Emits an error using a fixed event name and internally generated IDs and codes.</summary>
    public static void TryError(this IOperationalLog log, string eventName, Exception? exception,
        IReadOnlyDictionary<string, string> fields, Func<string, string, bool>? allowAdditionalField = null)
    {
        if (log is NullOperationalLog)
            return;

        try
        {
            var safeFields = SanitizeFields(fields, allowAdditionalField);
            if (exception is not null)
            {
                var type = exception.GetType();
                safeFields["exceptionType"] = Sanitize(type.FullName ?? type.Name);
            }
            log.Error(eventName, safeFields);
        }
        catch (Exception)
        {
            // Telemetry failures must never change the operation's outcome.
        }
    }

    public static Dictionary<string, string> SanitizeFields(IReadOnlyDictionary<string, string> fields, Func<string, string, bool>? allowAdditionalField = null)
    {
        var safe = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in fields)
        {
            if (name is "tenantId" or "refundId" or "paymentId" or "endpointId" or "keyId" or "retiredMode"
                or "deliveryId" or "eventId" or "clientId" or "result" or "attempt" or "exceptionType"
                || allowAdditionalField?.Invoke(name, value) == true)
                safe[name] = Sanitize(value);
        }
        return safe;
    }

    private static string Sanitize(string value) =>
        new(value.Where(character => !char.IsControl(character) && character is not ('\u2028' or '\u2029'))
            .Take(MaxFieldLength).ToArray());
}
