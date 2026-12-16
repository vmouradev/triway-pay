using System.Net;
using Triway.Pay.Modules.Webhooks.Application;

namespace Triway.Pay.Modules.Webhooks.Tests;

public sealed class DestinationPolicyTests
{
    [Theory]
    [InlineData("a b.example")]
    [InlineData("a;b.example")]
    [InlineData("a%b.example")]
    [InlineData("a\"b.example")]
    [InlineData("a'b.example")]
    [InlineData("a\u00a8b.example")]
    [InlineData("a\u037eb.example")]
    [InlineData("a\uff05b.example")]
    [InlineData("a\u200bb.example")]
    [InlineData("a\u00adb.example")]
    [InlineData("a\u202eb.example")]
    [InlineData("1e3")]
    [InlineData("hooks.1e3")]
    [InlineData("hooks.123")]
    [InlineData("hooks.0xff")]
    [InlineData("hooks.example.")]
    [InlineData("-a.example")]
    [InlineData("a-.example")]
    [InlineData("_x.example")]
    [InlineData("a..example")]
    public async Task RejectsNonLdhNamesBeforeDnsIncludingRedirects(string host)
    {
        var dns = new Dns("8.8.8.8");
        var policy = new DestinationPolicy(dns, maxRedirects: 1);
        var origin = (await policy.Evaluate("https://8.8.8.8/")).Destination!;
        Assert.False((await policy.Evaluate($"https://{host}/")).Allowed);
        Assert.False((await policy.EvaluateRedirect(origin, $"//{host}/")).Allowed);
        Assert.Empty(dns.Requests);
    }

    [Fact]
    public async Task DestinationRetainsTheApprovedAddressWhenConsumerMutatesScope()
    {
        var policy = new DestinationPolicy(new Dns("2606:4700::1111"));
        var destination = (await policy.Evaluate("https://a-1.3com/")).Destination!;
        destination.Addresses[0].ScopeId = 42;
        Assert.Equal(0, destination.Addresses[0].ScopeId);
    }

    [Fact]
    public async Task EnforcesLengthBoundariesAndNormalizesCase()
    {
        var label = new string('A', 63);
        var host = $"{label}.{label}.{label}.{label[..61]}";
        var dns = new Dns("8.8.8.8");
        var policy = new DestinationPolicy(dns);
        Assert.False((await policy.Evaluate($"https://{label}b.example/")).Allowed);
        Assert.False((await policy.Evaluate($"https://{host}b/")).Allowed);
        var destination = (await policy.Evaluate($"https://{host}/")).Destination!;
        Assert.Equal(host.ToLowerInvariant(), Assert.Single(dns.Requests));
        Assert.Equal(host.ToLowerInvariant(), destination.Uri.Host);
    }

    [Theory]
    [InlineData("not-a-url", DestinationDenialReason.InvalidUrl)]
    [InlineData("http://hooks.example/", DestinationDenialReason.SchemeNotAllowed)]
    [InlineData("https://user@hooks.example/", DestinationDenialReason.UserInfoNotAllowed)]
    [InlineData("https://@hooks.example/", DestinationDenialReason.UserInfoNotAllowed)]
    [InlineData("https://hooks.example:8080/", DestinationDenialReason.PortNotAllowed)]
    [InlineData("https://localhost/", DestinationDenialReason.HostNotAllowed)]
    [InlineData("https://localhost./", DestinationDenialReason.HostNotAllowed)]
    [InlineData("https://api.localhost/", DestinationDenialReason.HostNotAllowed)]
    [InlineData("https://intranet/", DestinationDenialReason.HostNotAllowed)]
    public async Task RejectsInvalidDestinationsBeforeResolving(string url, DestinationDenialReason reason)
    {
        var dns = new Dns("8.8.8.8");
        var result = await new DestinationPolicy(dns).Evaluate(url);

        Assert.False(result.Allowed);
        Assert.Equal(reason, result.DenialReason);
        Assert.Null(result.Destination);
        Assert.Empty(dns.Requests);
    }

    // Achados da revisão independente (agy) do B11a: contornos de userinfo, zone ID e literais IPv4 disfarçados.
    [Theory]
    [InlineData(" https://user:pass@hooks.example/")]
    [InlineData("\thttps://user:pass@hooks.example/")]
    [InlineData("https://user:pass@hooks.example/ ")]
    [InlineData("https://[2606:4700::1111%25eth0]/")]
    [InlineData("https://127.0.0.1./")]
    [InlineData("https://0177.0.0.1./")]
    [InlineData("https://2130706433./")]
    [InlineData("https://127。0。0。1/")]
    [InlineData("https://０１７７.0.0.1/")]
    public async Task RejectsUserInfoZoneIdAndDisguisedNumericHostsBeforeResolving(string url)
    {
        var dns = new Dns("8.8.8.8");
        var result = await new DestinationPolicy(dns).Evaluate(url);

        Assert.False(result.Allowed);
        Assert.Empty(dns.Requests);
    }

    [Fact]
    public async Task RedirectRejectsANullOrigin()
    {
        var policy = new DestinationPolicy(new Dns("8.8.8.8"), maxRedirects: 1);

        await Assert.ThrowsAsync<ArgumentNullException>(async () => await policy.EvaluateRedirect(null!, "https://a.example/"));
    }

    [Fact]
    public async Task RedirectWithLeadingWhitespaceCannotSmuggleUserInfo()
    {
        var policy = new DestinationPolicy(new Dns("8.8.8.8"), maxRedirects: 1);
        var origin = (await policy.Evaluate("https://hooks.example/")).Destination!;

        var result = await policy.EvaluateRedirect(origin, " https://user:pass@other.example/");

        Assert.False(result.Allowed);
    }

    [Theory]
    [InlineData("127.0.0.2")]
    [InlineData("10.255.255.255")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.255")]
    [InlineData("0.1.2.3")]
    [InlineData("224.0.0.1")]
    [InlineData("240.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("192.0.2.1")]
    [InlineData("198.18.0.1")]
    [InlineData("198.51.100.1")]
    [InlineData("203.0.113.1")]
    [InlineData("[::]")]
    [InlineData("[::1]")]
    [InlineData("[fc00::1]")]
    [InlineData("[fd00::1]")]
    [InlineData("[fe80::1]")]
    [InlineData("[ff02::1]")]
    [InlineData("[::ffff:127.0.0.1]")]
    [InlineData("[::ffff:192.168.1.1]")]
    [InlineData("[2001:db8::1]")]
    [InlineData("[2002:7f00:1::1]")]
    [InlineData("[3fff::1]")]
    [InlineData("2130706433")]
    [InlineData("0x7f.1")]
    [InlineData("0177.0.0.1")]
    public async Task DeniesNonPublicAddressesAsLiteralsAndDnsAnswers(string host)
    {
        var dns = new Dns("8.8.8.8");
        var result = await new DestinationPolicy(dns).Evaluate($"https://{host}/");

        Assert.Equal(DestinationDenialReason.NonPublicAddress, result.DenialReason);
        Assert.Empty(dns.Requests);

        var normalized = new Uri($"https://{host}/").DnsSafeHost;
        dns.Addresses = [IPAddress.Parse(normalized)];
        result = await new DestinationPolicy(dns).Evaluate("https://hooks.example/");

        Assert.Equal(DestinationDenialReason.NonPublicAddress, result.DenialReason);
    }

    [Fact]
    public async Task RequiresEveryDnsAnswerToBePublicAndRetainsApprovedAddresses()
    {
        var dns = new Dns("8.8.8.8", "192.168.10.1");
        var policy = new DestinationPolicy(dns);
        Assert.Equal(DestinationDenialReason.NonPublicAddress,
            (await policy.Evaluate("https://hooks.example/")).DenialReason);

        dns.Addresses = [];
        Assert.Equal(DestinationDenialReason.NoDnsAddresses,
            (await policy.Evaluate("https://hooks.example/")).DenialReason);

        dns.Addresses = [IPAddress.Parse("8.8.8.8"), IPAddress.Parse("2606:4700::1111")];
        var result = await policy.Evaluate("https://hooks.example/");
        var approved = dns.Addresses.ToArray();
        dns.Addresses[0] = IPAddress.Loopback;
        Assert.True(result.Allowed);
        Assert.Equal(approved, result.Destination!.Addresses);
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("[2606:4700::1111]")]
    [InlineData("[::ffff:8.8.8.8]")]
    public async Task PublicLiteralsBypassDnsAndRespectConfiguredPort(string host)
    {
        var dns = new Dns();
        var result = await new DestinationPolicy(dns, allowedPorts: [8443]).Evaluate($"https://{host}:8443/");

        Assert.True(result.Allowed);
        Assert.Single(result.Destination!.Addresses);
        Assert.Empty(dns.Requests);
    }

    [Fact]
    public async Task DefaultPolicyDeniesRedirects()
    {
        var dns = new Dns("8.8.8.8");
        var policy = new DestinationPolicy(dns);
        var origin = (await policy.Evaluate("https://hooks.example/original")).Destination!;

        Assert.Equal(DestinationDenialReason.RedirectLimitExceeded,
            (await policy.EvaluateRedirect(origin, "/new")).DenialReason);
        Assert.Single(dns.Requests);
    }

    [Fact]
    public async Task RedirectsRecheckDnsAndCountEachAllowedHop()
    {
        var dns = new Dns("8.8.8.8");
        var policy = new DestinationPolicy(dns, maxRedirects: 2);
        var origin = (await policy.Evaluate("https://hooks.example/original")).Destination!;

        dns.Addresses = [IPAddress.Loopback];
        Assert.Equal(DestinationDenialReason.NonPublicAddress,
            (await policy.EvaluateRedirect(origin, "/next")).DenialReason);
        dns.Addresses = [IPAddress.Parse("8.8.8.8")];
        var first = (await policy.EvaluateRedirect(origin, "/next")).Destination!;
        var second = (await policy.EvaluateRedirect(first, "//second.example/final")).Destination!;

        Assert.Equal(new Uri("https://hooks.example/next"), first.Uri);
        Assert.Equal(new Uri("https://second.example/final"), second.Uri);
        Assert.Equal(2, second.RedirectCount);
        Assert.Equal(DestinationDenialReason.RedirectLimitExceeded,
            (await policy.EvaluateRedirect(second, "/extra")).DenialReason);
        Assert.Equal(new[] { "hooks.example", "hooks.example", "hooks.example", "second.example" }, dns.Requests);
    }

    [Theory]
    [InlineData("http://public.example/", DestinationDenialReason.SchemeNotAllowed)]
    [InlineData("//user@public.example/", DestinationDenialReason.UserInfoNotAllowed)]
    [InlineData("//@public.example/", DestinationDenialReason.UserInfoNotAllowed)]
    [InlineData("https://public.example:8080/", DestinationDenialReason.PortNotAllowed)]
    [InlineData("//169.254.169.254/", DestinationDenialReason.NonPublicAddress)]
    public async Task RedirectTargetsUseTheFullPolicy(string location, DestinationDenialReason reason)
    {
        var policy = new DestinationPolicy(new Dns("8.8.8.8"), maxRedirects: 1);
        var origin = (await policy.Evaluate("https://hooks.example/")).Destination!;

        Assert.Equal(reason, (await policy.EvaluateRedirect(origin, location)).DenialReason);
    }

    private sealed class Dns(params string[] addresses) : IDnsResolver
    {
        public List<string> Requests { get; } = [];
        public IPAddress[] Addresses { get; set; } = addresses.Select(IPAddress.Parse).ToArray();

        public ValueTask<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
        {
            Requests.Add(host);
            return ValueTask.FromResult<IReadOnlyList<IPAddress>>(Addresses);
        }
    }
}
