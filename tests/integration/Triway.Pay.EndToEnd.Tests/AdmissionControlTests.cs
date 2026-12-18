using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Triway.Pay.Api;

namespace Triway.Pay.EndToEnd.Tests;

[Collection("Host environment")]
public sealed class AdmissionControlTests
{
    private static WebApplication CreateApp(string? max = "1", string? queue = "2", string? timeout = "30000")
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration[AdmissionControl.Key] = max;
        builder.Configuration["Admission:MaxQueue"] = queue;
        builder.Configuration["Admission:QueueTimeoutMs"] = timeout;
        return builder.Build();
    }

    private static RequestDelegate Pipeline(WebApplication app, TaskCompletionSource gate)
    {
        AdmissionControl.Use(app);
        app.Run(context => context.Request.Path == "/slow" ? gate.Task : Task.CompletedTask);
        return ((IApplicationBuilder)app).Build();
    }

    private static DefaultHttpContext Read(string path = "/read", Guid? client = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = path;
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        if (client.HasValue)
            context.Request.Headers.Authorization = $"Bearer {client:N}";
        return context;
    }

    private static void AssertBusy(HttpContext context)
    {
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.Equal("1", context.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task MaxInFlightAloneWaitsAndServesTheReadWhenCapacityReturns()
    {
        await using var app = CreateApp(queue: null, timeout: null);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var send = Pipeline(app, gate);
        var running = send(Read("/slow"));
        var read = Read();
        var waiting = send(read);
        Assert.False(waiting.IsCompleted);

        gate.SetResult();
        await Task.WhenAll(running, waiting);
        Assert.Equal(StatusCodes.Status200OK, read.Response.StatusCode);
    }

    [Fact]
    public async Task TimeoutReturnsRetryAfterAndFreesTheQueueSlot()
    {
        using var metrics = new MeasurementLog();
        await using var app = CreateApp(timeout: "100");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var send = Pipeline(app, gate);
        var running = send(Read("/slow"));
        var read = Read();
        var waiting = send(read);
        Assert.False(waiting.IsCompleted);
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        AssertBusy(read);
        Assert.Equal(1, metrics.Total("triway.admission.rejected"));

        var replacement = send(Read());
        Assert.False(replacement.IsCompleted);
        gate.SetResult();
        await Task.WhenAll(running, replacement);
    }

    [Fact]
    public async Task TwoClientsShareTheQueueAndExcessReadsAreRejectedImmediately()
    {
        await using var app = CreateApp();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var send = Pipeline(app, gate);
        var running = send(Read("/slow"));
        var client = Guid.NewGuid();
        var first = Read(client: client);
        var waiting = send(first);
        Assert.False(waiting.IsCompleted);

        var excess = Read(client: client);
        excess.Request.Headers.Authorization = $"bearer   {client:N}";
        await send(excess).WaitAsync(TimeSpan.FromSeconds(2));
        AssertBusy(excess);

        var second = Read(client: Guid.NewGuid());
        var other = send(second);
        Assert.False(other.IsCompleted);
        var full = Read(client: Guid.NewGuid());
        await send(full).WaitAsync(TimeSpan.FromSeconds(2));
        AssertBusy(full);

        gate.SetResult();
        await Task.WhenAll(running, waiting, other);
        Assert.Equal(StatusCodes.Status200OK, first.Response.StatusCode);
        Assert.Equal(StatusCodes.Status200OK, second.Response.StatusCode);
    }

    [Fact]
    public async Task AbortingAQueuedReadFreesBothLimitsBeforeTheRunningReadEnds()
    {
        await using var app = CreateApp(queue: "1");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var send = Pipeline(app, gate);
        var running = send(Read("/slow"));
        using var abort = new CancellationTokenSource();
        var read = Read();
        read.RequestAborted = abort.Token;
        var waiting = send(read);
        Assert.False(waiting.IsCompleted);
        abort.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(2)));

        var next = Read();
        var replacement = send(next);
        Assert.False(replacement.IsCompleted);
        gate.SetResult();
        await Task.WhenAll(running, replacement);
        Assert.Equal(StatusCodes.Status200OK, next.Response.StatusCode);
    }

    [Fact]
    public async Task FailedReadsReturnCapacityAndAnonymousClientsShareAnIpQuota()
    {
        await using var app = CreateApp(max: "2");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var send = Pipeline(app, gate);
        var first = send(Read("/slow"));
        var second = send(Read("/slow"));
        var waiting = send(Read());
        Assert.False(waiting.IsCompleted);

        var excess = Read();
        await send(excess).WaitAsync(TimeSpan.FromSeconds(2));
        AssertBusy(excess);

        var other = Read();
        other.Connection.RemoteIpAddress = IPAddress.IPv6Loopback;
        var another = send(other);
        Assert.False(another.IsCompleted);

        gate.SetException(new InvalidOperationException());
        await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        await Assert.ThrowsAsync<InvalidOperationException>(() => second);
        await Task.WhenAll(waiting, another).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(StatusCodes.Status200OK, other.Response.StatusCode);
    }

    [Fact]
    public async Task WritesAndHealthBypassSaturatedReadsOverHttp()
    {
        await using var app = CreateApp(queue: "1");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AdmissionControl.Use(app);
        app.MapGet("/slow", async () => { entered.TrySetResult(); await gate.Task; });
        app.MapGet("/health", () => Results.Ok());
        app.MapGet("/health/ready", () => Results.Ok());
        app.MapMethods("/slow", ["POST", "PUT", "PATCH", "DELETE"], () => Results.Accepted());
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(5) };
        var running = http.GetAsync("/slow");
        try
        {
            await entered.Task.WaitAsync(http.Timeout);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/health")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/health/ready")).StatusCode);
            var methods = new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete };
            var writes = methods.Select(method => http.SendAsync(new HttpRequestMessage(method, "/slow")));
            Assert.All(await Task.WhenAll(writes), response => Assert.Equal(HttpStatusCode.Accepted, response.StatusCode));
        }
        finally
        {
            gate.TrySetResult();
        }
        Assert.Equal(HttpStatusCode.OK, (await running).StatusCode);
    }

    [Fact]
    public async Task AbsentSettingMeansNoLimit()
    {
        await using var app = CreateApp(null, null, null);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var send = Pipeline(app, gate);
        var running = send(Read("/slow"));
        var reads = Enumerable.Range(0, 20).Select(_ => Read()).ToArray();
        await Task.WhenAll(reads.Select(send.Invoke)).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.All(reads, read => Assert.Equal(StatusCodes.Status200OK, read.Response.StatusCode));
        gate.SetResult();
        await running;
    }

    [Theory]
    [InlineData(AdmissionControl.Key, "0")]
    [InlineData(AdmissionControl.Key, "-1")]
    [InlineData(AdmissionControl.Key, "abc")]
    [InlineData(AdmissionControl.Key, "100001")]
    [InlineData(AdmissionControl.Key, "")]
    [InlineData("Admission:MaxQueue", "0")]
    [InlineData("Admission:MaxQueue", "100001")]
    [InlineData("Admission:MaxQueue", " 3")]
    [InlineData("Admission:QueueTimeoutMs", "0")]
    [InlineData("Admission:QueueTimeoutMs", "100001")]
    [InlineData("Admission:QueueTimeoutMs", "abc")]
    public async Task InvalidSettingRefusesToStart(string key, string value)
    {
        await using var app = CreateApp();
        app.Configuration[key] = value;
        var error = Assert.Throws<RateLimitConfigurationException>(() => AdmissionControl.Use(app));
        Assert.Contains(key, error.Message);
    }
}
