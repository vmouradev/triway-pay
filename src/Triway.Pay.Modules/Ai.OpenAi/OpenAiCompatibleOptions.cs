namespace Triway.Pay.Modules.Ai.OpenAi;

/// <summary>Validated settings for any service that speaks the OpenAI Chat Completions protocol.</summary>
public sealed class OpenAiCompatibleOptions
{
    public const string DefaultBaseUrl = "https://api.openai.com/v1/";
    public Uri BaseUrl { get; }
    public string Model { get; }
    public TimeSpan Timeout { get; }
    internal string ApiKey { get; }

    public OpenAiCompatibleOptions(string? baseUrl, string model, string apiKey, TimeSpan? timeout = null)
    {
        var address = string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && IsLoopback(uri))) ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.Port == 0 ||
            address.Contains("..") || address.Any(char.IsWhiteSpace))
            throw new ArgumentException("Invalid AI service address.");
        if (string.IsNullOrEmpty(model) || model.Length > 128 ||
            model.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.' or '/' or ':')))
            throw new ArgumentException("Invalid AI model name.");
        if (string.IsNullOrEmpty(apiKey) || apiKey.Any(c => c is < '!' or > '~'))
            throw new ArgumentException("Invalid AI service key.");
        var limit = timeout ?? TimeSpan.FromSeconds(30);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limit, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, TimeSpan.FromSeconds(120));

        BaseUrl = new Uri(uri.AbsoluteUri.EndsWith('/') ? uri.AbsoluteUri : uri.AbsoluteUri + "/");
        Model = model;
        ApiKey = apiKey;
        Timeout = limit;
    }

    public override string ToString() => $"OpenAiCompatibleOptions {{ BaseUrl = {BaseUrl}, Model = {Model}, ApiKey = REDACTED }}";

    // Uri lowercases hosts and "localhost.evil.com" is not loopback; the IP check covers 127.x and ::1.
    private static bool IsLoopback(Uri uri) =>
        uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6
            ? uri.IsLoopback
            : uri.Host == "localhost";
}
