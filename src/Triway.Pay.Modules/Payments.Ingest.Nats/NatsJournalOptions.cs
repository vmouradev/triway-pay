using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Triway.Pay.Modules.Payments.Ingest.Nats;

internal sealed class NatsJournalOptions
{
    private const string Prefix = "PaymentIngest:Journal:Nats:";

    public string Url { get; }
    public string StreamName { get; }
    public string DlqStreamName => StreamName + "_DLQ";
    public string Subject { get; }
    public string DlqSubject { get; }
    public string ConsumerName { get; }
    public long MaxBytes { get; }
    public TimeSpan DuplicateWindow { get; }
    public int Replicas { get; }
    public TimeSpan AckWait { get; }
    public int MaxDeliver { get; }

    public NatsJournalOptions(IConfiguration configuration)
    {
        Url = configuration[Prefix + nameof(Url)] ?? "";
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("nats" or "tls")
            || uri.Host.Length == 0 || uri.Port == 0 || uri.AbsolutePath != "/" || uri.Query.Length != 0
            || uri.Fragment.Length != 0 || Url.Contains(',') || Url.Any(char.IsWhiteSpace))
            throw Invalid(nameof(Url));

        StreamName = Name(nameof(StreamName), "PAYMENT_INGEST", 251);
        ConsumerName = Name(nameof(ConsumerName), "payment_drain", 255);
        Subject = SubjectName(nameof(Subject), "payments.ingest");
        DlqSubject = SubjectName(nameof(DlqSubject), "payments.ingest.dlq");
        if (Subject == DlqSubject)
            throw Invalid(nameof(DlqSubject));

        MaxBytes = Number(nameof(MaxBytes), 268435456, long.MaxValue);
        DuplicateWindow = TimeSpan.FromSeconds(Number("DuplicateWindowSeconds", 120, int.MaxValue));
        Replicas = (int)Number(nameof(Replicas), 1, 5);
        AckWait = TimeSpan.FromSeconds(Number("AckWaitSeconds", 30, int.MaxValue));
        MaxDeliver = (int)Number(nameof(MaxDeliver), -1, int.MaxValue);

        string Name(string key, string fallback, int maxLength)
        {
            var name = configuration[Prefix + key] ?? fallback;
            return name.Length > 0 && name.Length <= maxLength && name.All(IsNameCharacter) ? name : throw Invalid(key);
        }

        string SubjectName(string key, string fallback)
        {
            var subject = configuration[Prefix + key] ?? fallback;
            return subject.Split('.').All(part => part.Length > 0 && part.All(IsNameCharacter))
                ? subject : throw Invalid(key);
        }

        long Number(string key, long fallback, long max)
        {
            var raw = configuration[Prefix + key];
            if (raw is null)
                return fallback;
            if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                && ((value > 0 && value <= max) || (key == nameof(MaxDeliver) && value == -1)))
                return value;
            throw Invalid(key);
        }
    }

    private static bool IsNameCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_';

    private static InvalidOperationException Invalid(string key) => new($"Invalid configuration for {Prefix}{key}.");
}
