using System.Collections.Frozen;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Triway.Pay.Modules.Risk;

public sealed class RiskPolicy
{
    public string Version { get; }
    public FrozenDictionary<string, long> Limits { get; }
    public TimeSpan Window { get; }
    public int VelocityAt { get; }
    public int AuthAt { get; }
    public int MinimumRefunds { get; }
    public int RefundPercent { get; }
    public int Quota { get; }
    public int ReviewAt { get; }

    /// <summary>SHA-256 of every parameter, so two policies sharing a version string still differ in the digest.</summary>
    public string Fingerprint { get; }

    public RiskPolicy(string version, IReadOnlyDictionary<string, long> limits, TimeSpan window,
        int velocityAt, int authAt, int minimumRefunds, int refundPercent, int quota, int reviewAt)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if (string.IsNullOrEmpty(version) || version.Length > 64 ||
            version.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '.' or '_')))
            throw new ArgumentException("Invalid policy version.", nameof(version));
        if (limits.Count is 0 or > 256 || limits.Any(x => !SecurityEvent.ValidCurrency(x.Key) || x.Value <= 0))
            throw new ArgumentException("Invalid per-currency limits.", nameof(limits));
        if (window < TimeSpan.FromSeconds(1) || window > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(window));
        if (velocityAt <= 0 || authAt <= 0 || minimumRefunds <= 0 || quota <= 0 ||
            refundPercent is < 1 or > 100 || reviewAt is < 1 or > 100)
            throw new ArgumentException("Invalid risk thresholds.");

        Version = version;
        Limits = limits.ToFrozenDictionary(StringComparer.Ordinal);
        Window = window;
        VelocityAt = velocityAt;
        AuthAt = authAt;
        MinimumRefunds = minimumRefunds;
        RefundPercent = refundPercent;
        Quota = quota;
        ReviewAt = reviewAt;
        Fingerprint = ComputeFingerprint();
    }

    private string ComputeFingerprint()
    {
        var text = string.Join('|', "risk-policy-v1", Version, Window.Ticks, VelocityAt, AuthAt, MinimumRefunds,
            RefundPercent, Quota, ReviewAt,
            string.Join(',', Limits.OrderBy(x => x.Key, StringComparer.Ordinal)
                .Select(x => x.Key + "=" + x.Value.ToString(CultureInfo.InvariantCulture))));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
