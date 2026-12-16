namespace Triway.Pay.Modules.Webhooks.Vault;

public sealed class VaultTransitOptions
{
    public Uri Address { get; }
    public string KeyName { get; }
    internal string Token { get; }

    public VaultTransitOptions(string address, string keyName, string token, string environmentName)
    {
        if (environmentName is not ("Development" or "Testing") ||
            !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && IsLocal(uri))) ||
            uri.UserInfo.Length != 0 || uri.PathAndQuery != "/" || uri.Fragment.Length != 0 || uri.Port == 0 ||
            string.IsNullOrEmpty(keyName) || keyName.Length > 128 ||
            keyName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')) ||
            string.IsNullOrEmpty(token) || token.Any(c => c is < '!' or > '~'))
            throw new ArgumentException("Invalid local Vault configuration.");

        Address = uri;
        KeyName = keyName;
        Token = token;
    }

    private static bool IsLocal(Uri uri)
    {
        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
            return uri.IsLoopback;

        // Uri normalizes the alias "loopback" to "localhost".
        return uri.Host == "localhost" &&
            uri.OriginalString.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase);
    }
}
