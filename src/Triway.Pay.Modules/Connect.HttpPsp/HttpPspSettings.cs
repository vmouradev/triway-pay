using System.Collections.Frozen;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Triway.Pay.Modules.Connect.Contracts;

namespace Triway.Pay.Modules.Connect.HttpPsp;

public sealed class HttpPspSettings
{
    public Uri BaseAddress { get; }
    internal string Token { get; }
    internal TimeSpan Timeout { get; }
    internal FrozenDictionary<string, ProviderStatus> StatusMap { get; }

    public HttpPspSettings(string? baseAddress, string? token, int timeoutSeconds,
        IReadOnlyDictionary<string, ProviderStatus> statusMap)
    {
        if (!Uri.TryCreate(baseAddress, UriKind.Absolute, out var uri) ||
            !(uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback) ||
            IsInternalDestination(uri) || uri.Port == 0 || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            token == null || !Regex.IsMatch(token, @"\A[A-Za-z0-9._~+/-]+=*\z") ||
            timeoutSeconds is < 1 or > 120 || statusMap.Count == 0 ||
            statusMap.Values.All(status => status == ProviderStatus.Unknown) ||
            statusMap.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || !Enum.IsDefined(pair.Value)))
            throw new ArgumentException("Configuração inválida do PSP HTTP.");

        BaseAddress = new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
        Token = token;
        Timeout = TimeSpan.FromSeconds(timeoutSeconds);
        StatusMap = statusMap.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static bool IsInternalDestination(Uri uri)
    {
        if (uri.IsLoopback)
            return false;
        if (uri.HostNameType != UriHostNameType.Dns)
            return IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && IsInternal(address);
        return !uri.Host.Contains('.');
    }

    internal static bool IsInternal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        var bytes = address.GetAddressBytes();
        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => bytes[0] is 0 or 10 or 127 or >= 224 || bytes[0] == 100 && bytes[1] is >= 64 and <= 127 ||
                bytes[0] == 169 && bytes[1] == 254 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 ||
                bytes[0] == 192 && bytes[1] == 168,
            AddressFamily.InterNetworkV6 => address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast ||
                (bytes[0] & 0xFE) == 0xFC || IPAddress.IsLoopback(address) || address.Equals(IPAddress.IPv6Any),
            _ => true
        };
    }
}
