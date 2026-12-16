using Triway.Pay.SharedKernel;

namespace Triway.Pay.Modules.Payments.Tests;

public sealed class OperationalLogTests
{
    [Fact]
    public void ErrorFiltersFieldNamesStripsLineBreaksAndTruncatesValues()
    {
        var log = new RecordingLog();
        var longResult = new string('a', 128);
        var exception = new InvalidOperationException("senha=abc123", new Exception("synthetic card data"));

        log.TryError("test.failed", exception, new Dictionary<string, string>
        {
            ["tenantId"] = "tenant\r\nline\u0085next\u2028line\u2029end",
            ["result"] = "\r" + longResult + "discarded",
            ["exceptionType"] = "untrusted",
            ["message"] = exception.Message,
            ["payload"] = "synthetic card data"
        });

        var entry = Assert.Single(log.Entries);
        Assert.Equal("test.failed", entry.Name);
        Assert.Equal(3, entry.Fields.Count);
        Assert.Equal("tenantlinenextlineend", entry.Fields["tenantId"]);
        Assert.Equal(longResult, entry.Fields["result"]);
        Assert.Equal(typeof(InvalidOperationException).FullName, entry.Fields["exceptionType"]);
        Assert.All(entry.Fields.Values, value =>
        {
            Assert.DoesNotContain("senha=abc123", value);
            Assert.DoesNotContain("synthetic card data", value);
        });
    }
}

internal sealed class RecordingLog : IOperationalLog
{
    public List<(string Name, IReadOnlyDictionary<string, string> Fields)> Entries { get; } = [];
    public bool IsThrowing { get; init; }

    public void Error(string eventName, IReadOnlyDictionary<string, string> fields)
    {
        Entries.Add((eventName, fields));
        if (IsThrowing)
            throw new InvalidOperationException("logger unavailable");
    }
}
