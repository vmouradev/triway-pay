using Triway.Pay.Modules.Ai.OpenAi;

namespace Triway.Pay.Modules.Ai.Tests;

public sealed class OpenAiCompatibleOptionsTests
{
    private const string Key = "chave-de-teste";

    [Fact]
    public void DefaultsToTheOfficialEndpointAndNormalizesTheBasePath()
    {
        var options = new OpenAiCompatibleOptions(null, "modelo-x", Key);
        Assert.Equal("https://api.openai.com/v1/", options.BaseUrl.AbsoluteUri);
        Assert.Equal(TimeSpan.FromSeconds(30), options.Timeout);
        Assert.Equal("modelo-x", options.Model);
        Assert.Equal("https://api.openai.com/v1/", new OpenAiCompatibleOptions("", "m", Key).BaseUrl.AbsoluteUri);
    }

    [Theory]
    [InlineData("https://example.org/v1", "https://example.org/v1/")]
    [InlineData("https://example.org/v1/", "https://example.org/v1/")]
    [InlineData("https://example.org:8443/api/openai", "https://example.org:8443/api/openai/")]
    [InlineData("http://localhost:20128/v1", "http://localhost:20128/v1/")]
    [InlineData("http://127.0.0.1:8080/v1", "http://127.0.0.1:8080/v1/")]
    [InlineData("http://[::1]:8080/v1", "http://[::1]:8080/v1/")]
    public void AcceptsHttpsAnywhereAndHttpOnlyOnLoopback(string address, string expected) =>
        Assert.Equal(expected, new OpenAiCompatibleOptions(address, "m", Key).BaseUrl.AbsoluteUri);

    [Theory]
    [InlineData("http://example.org/v1")]
    [InlineData("http://localhost.evil.com/v1")]
    [InlineData("http://127.0.0.1.evil.com/v1")]
    [InlineData("http://127.0.0.1@evil.com/v1")]
    [InlineData("https://user:pass@example.org/v1")]
    [InlineData("https://example.org/v1?x=1")]
    [InlineData("https://example.org/v1#frag")]
    [InlineData("https://example.org/v1/../admin")]
    [InlineData("https://example.org/v 1")]
    [InlineData("ftp://example.org/v1")]
    [InlineData("example.org/v1")]
    [InlineData("https://example.org:0/v1")]
    public void RejectsUnsafeAddresses(string address) =>
        Assert.Throws<ArgumentException>(() => new OpenAiCompatibleOptions(address, "m", Key));

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a b")]
    [InlineData("a\nb")]
    [InlineData("modelo;rm")]
    public void RejectsInvalidModelNames(string model) =>
        Assert.Throws<ArgumentException>(() => new OpenAiCompatibleOptions(null, model, Key));

    [Fact]
    public void AcceptsProviderStyleModelNames() =>
        Assert.Equal("provider/modelo-1.5:latest", new OpenAiCompatibleOptions(null, "provider/modelo-1.5:latest", Key).Model);

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("tem espaco")]
    [InlineData("quebra\nlinha")]
    public void RejectsInvalidKeys(string key) =>
        Assert.Throws<ArgumentException>(() => new OpenAiCompatibleOptions(null, "m", key));

    [Theory]
    [InlineData(0)]
    [InlineData(121)]
    public void RejectsOutOfRangeTimeouts(int seconds) =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OpenAiCompatibleOptions(null, "m", Key, TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void NeverEchoesTheKeyOrTheAddressInErrorsOrText()
    {
        const string marker = "SEGREDO-NAO-VAZAR";
        var error = Assert.Throws<ArgumentException>(() =>
            new OpenAiCompatibleOptions($"http://{marker}.example.org/v1", "m", marker));
        Assert.DoesNotContain(marker, error.ToString());
        var options = new OpenAiCompatibleOptions(null, "m", marker);
        Assert.DoesNotContain(marker, options.ToString());
        Assert.Contains("REDACTED", options.ToString());
    }
}
