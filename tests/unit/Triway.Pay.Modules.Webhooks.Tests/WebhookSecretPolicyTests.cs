using Triway.Pay.Modules.Webhooks.Domain;

namespace Triway.Pay.Modules.Webhooks.Tests;

public sealed class WebhookSecretPolicyTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private readonly WebhookSecret old = new("old", Start.AddDays(-8), null, Start);

    [Fact]
    public void OverlapIsMeasuredFromSuccessorAndEndsAtSevenDays()
    {
        Assert.Equal(TimeSpan.FromHours(24), WebhookSecretPolicy.MinOverlap);
        Assert.Equal(TimeSpan.FromDays(7), WebhookSecretPolicy.MaxOverlap);
        Assert.Equal(5, WebhookSecretPolicy.MaxValidKeys);
        Assert.False(old.CanRetire(Start.AddHours(24).AddTicks(-1), RetirementRequest.Scheduled));
        Assert.True(old.CanRetire(Start, RetirementRequest.Immediate));
        foreach (var now in new[] { Start.AddHours(24), Start.AddDays(6).AddHours(23), Start.AddDays(7).AddTicks(-1) })
        {
            Assert.True(old.CanVerify(now));
            Assert.True(old.CanRetire(now, RetirementRequest.Scheduled));
        }
        var expiry = Start.AddDays(7);
        Assert.False(old.CanVerify(expiry));
        Assert.False(old.CanRetire(expiry, RetirementRequest.Scheduled));
        Assert.False(old.CanRetire(expiry, RetirementRequest.Immediate));
        Assert.Equal(["Scheduled", "Immediate"], Enum.GetNames<RetirementRequest>());
        Assert.Throws<ArgumentOutOfRangeException>(() => old.CanRetire(Start, (RetirementRequest)2));
    }

    [Fact]
    public void CurrentNeverExpiresAndRetiredNeverReturns()
    {
        var current = old with { SupersededAt = null };
        var retired = old with { RetiredAt = Start };
        Assert.True(current.CanVerify(DateTimeOffset.MaxValue));
        Assert.False(retired.CanVerify(Start));
        foreach (var mode in Enum.GetValues<RetirementRequest>())
        {
            Assert.False(current.CanRetire(DateTimeOffset.MaxValue, mode));
            Assert.False(retired.CanRetire(Start.AddDays(2), mode));
        }
    }
}
