using System.Net;

namespace Triway.Pay.Modules.Webhooks.Application;

public enum DestinationDenialReason
{
    InvalidUrl,
    SchemeNotAllowed,
    UserInfoNotAllowed,
    PortNotAllowed,
    HostNotAllowed,
    NonPublicAddress,
    NoDnsAddresses,
    RedirectLimitExceeded
}

public sealed class ValidatedDestination
{
    private readonly byte[][] _addresses;

    internal ValidatedDestination(Uri uri, IPAddress[] addresses, int redirectCount)
    {
        Uri = uri;
        _addresses = addresses.Select(address => address.GetAddressBytes()).ToArray();
        RedirectCount = redirectCount;
    }

    public Uri Uri { get; }
    // IPAddress is mutable even when exposed through a read-only collection.
    public IReadOnlyList<IPAddress> Addresses => Array.ConvertAll(_addresses, bytes => new IPAddress(bytes));
    public int RedirectCount { get; }
}

public sealed class DestinationDecision
{
    internal DestinationDecision(ValidatedDestination destination) => Destination = destination;
    internal DestinationDecision(DestinationDenialReason reason) => DenialReason = reason;

    public bool Allowed => Destination is not null;
    public ValidatedDestination? Destination { get; }
    public DestinationDenialReason? DenialReason { get; }
}
