using System.Globalization;
using System.Net;

namespace Triway.Pay.Modules.Webhooks.Application;

public sealed class DestinationPolicy
{
    private readonly IDnsResolver _dns;
    private readonly HashSet<int> _allowedPorts;
    private readonly int _maxRedirects;

    public DestinationPolicy(IDnsResolver dns, IEnumerable<int>? allowedPorts = null, int maxRedirects = 0)
    {
        ArgumentNullException.ThrowIfNull(dns);
        ArgumentOutOfRangeException.ThrowIfNegative(maxRedirects);
        _allowedPorts = new HashSet<int>(allowedPorts ?? [443]);
        if (_allowedPorts.Any(port => port is < 1 or > 65535))
            throw new ArgumentException("Allowed ports must be between 1 and 65535.", nameof(allowedPorts));

        _dns = dns;
        _maxRedirects = maxRedirects;
    }

    public ValueTask<DestinationDecision> Evaluate(string? url, CancellationToken cancellationToken = default) =>
        !HasWhitespaceOrControl(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? EvaluateUri(uri, 0, cancellationToken)
            : ValueTask.FromResult(new DestinationDecision(DestinationDenialReason.InvalidUrl));

    public ValueTask<DestinationDecision> EvaluateRedirect(ValidatedDestination origin, string? location,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(origin);
        if (origin.RedirectCount >= _maxRedirects)
            return ValueTask.FromResult(new DestinationDecision(DestinationDenialReason.RedirectLimitExceeded));

        if (string.IsNullOrEmpty(location) || HasWhitespaceOrControl(location))
            return ValueTask.FromResult(new DestinationDecision(DestinationDenialReason.InvalidUrl));

        if (location.StartsWith("//", StringComparison.Ordinal))
            location = origin.Uri.Scheme + ":" + location;

        if (!Uri.IsWellFormedUriString(location, UriKind.RelativeOrAbsolute) ||
            !Uri.TryCreate(origin.Uri, location, out var target))
            return ValueTask.FromResult(new DestinationDecision(DestinationDenialReason.InvalidUrl));

        return EvaluateUri(target, origin.RedirectCount + 1, cancellationToken);
    }

    public bool AllowsRegistration(string? url) =>
        !HasWhitespaceOrControl(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        CheckSyntax(uri, out _, out _) is null;

    private DestinationDecision? CheckSyntax(Uri uri, out IPAddress? literal, out string host)
    {
        literal = null;
        host = string.Empty;
        if (uri.Scheme != Uri.UriSchemeHttps)
            return new(DestinationDenialReason.SchemeNotAllowed);
        if (!uri.IsWellFormedOriginalString())
            return new(DestinationDenialReason.InvalidUrl);
        var authority = OriginalAuthority(uri);
        if (uri.UserInfo.Length != 0 || authority.Contains('@'))
            return new(DestinationDenialReason.UserInfoNotAllowed);
        if (!System.Text.Ascii.IsValid(authority) || authority.Contains('%'))
            return new(DestinationDenialReason.HostNotAllowed);
        if (!_allowedPorts.Contains(uri.Port))
            return new(DestinationDenialReason.PortNotAllowed);

        if (IPAddress.TryParse(uri.DnsSafeHost, out literal))
            return PublicIpAddresses.Contains(literal) ? null : new(DestinationDenialReason.NonPublicAddress);
        if (uri.HostNameType != UriHostNameType.Dns || !TryGetDnsHost(uri, out host))
            return new(DestinationDenialReason.HostNotAllowed);
        return null;
    }

    private async ValueTask<DestinationDecision> EvaluateUri(Uri uri, int redirectCount, CancellationToken cancellationToken)
    {
        if (CheckSyntax(uri, out var literal, out var host) is { } denial)
            return denial;
        if (literal is not null)
            return new(new ValidatedDestination(uri, [literal], redirectCount));

        var addresses = (await _dns.ResolveAsync(host, cancellationToken).ConfigureAwait(false)).ToArray();

        if (addresses.Length == 0)
            return new(DestinationDenialReason.NoDnsAddresses);
        if (addresses.Any(address => !PublicIpAddresses.Contains(address)))
            return new(DestinationDenialReason.NonPublicAddress);

        // The HTTP adapter must connect to an approved IP without resolving the host again
        // (DNS rebinding), while retaining the URI host for TLS and HTTP.
        return new(new ValidatedDestination(uri, addresses, redirectCount));
    }

    // Espaço ou controle em qualquer posição (inclusive nas pontas) é sempre inválido: o Uri apara as pontas
    // mas OriginalString não, e isso já permitiu esconder userinfo.
    private static bool HasWhitespaceOrControl(string? text) =>
        text is not null && text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));

    private static ReadOnlySpan<char> OriginalAuthority(Uri uri)
    {
        var original = uri.OriginalString.AsSpan();
        var authority = original[(original.IndexOf("://", StringComparison.Ordinal) + 3)..];
        var end = authority.IndexOfAny('/', '?', '#');
        return end < 0 ? authority : authority[..end];
    }

    private static bool TryGetDnsHost(Uri uri, out string host)
    {
        host = uri.Host.ToLowerInvariant();
        if (host.Length > 253 || !host.Contains('.') || host.EndsWith(".localhost", StringComparison.Ordinal))
            return false;
        var labels = host.Split('.');
        var last = labels[^1];
        if (last.StartsWith("0x", StringComparison.Ordinal) ||
            (last.Length > 0 && char.IsAsciiDigit(last[0]) &&
             double.TryParse(last, NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out _)))
            return false;

        return labels.All(label => label.Length is >= 1 and <= 63 && label[0] != '-' && label[^1] != '-' &&
                label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'));
    }
}
