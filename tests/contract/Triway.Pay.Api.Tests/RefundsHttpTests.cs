using System.Net;
using System.Text;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Application;
using Triway.Pay.Modules.Payments.Domain;
using Triway.Pay.SharedKernel;

namespace Triway.Pay.Api.Tests;

public sealed partial class PaymentsHttpTests
{
    private const string RefundBody = """{"amountMinor":30000,"currency":"BRL"}""";
    private readonly Guid _capturedPayment = Guid.NewGuid();
    private readonly Guid _uncapturedPayment = Guid.NewGuid();
    private RefundPorts _refunds = null!;

    [Fact]
    public async Task SuspendedTenantCannotRequestOrReadRefunds()
    {
        using var post = await PostRefund(_capturedPayment, "suspended");
        using var get = await GetRefund(Guid.NewGuid(), "suspended");
        await AssertForbidden(post, "suspended");
        await AssertForbidden(get, "suspended");
        Assert.Equal(0, _refunds.Count);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("write-only", HttpStatusCode.Forbidden)]
    public async Task RefundEndpointsRequireCredentialsAndTheirOwnScopes(string? token, HttpStatusCode status)
    {
        using var post = await PostRefund(_capturedPayment, token);
        using var get = await GetRefund(Guid.NewGuid(), token);
        await AssertProblem(post, status);
        await AssertProblem(get, status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("invalid key")]
    [InlineData("invalid,key")]
    public async Task RefundRejectsInvalidKey(string? key)
    {
        using var response = await PostRefund(_capturedPayment, keys: key is null ? [] : [key]);
        await AssertProblem(response, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task RefundRejectsDuplicateAndOverlongKeys()
    {
        using var duplicate = await PostRefund(_capturedPayment, keys: ["first", "second"]);
        using var overlong = await PostRefund(_capturedPayment, keys: [new string('a', 256)]);
        await AssertProblem(duplicate, HttpStatusCode.BadRequest);
        await AssertProblem(overlong, HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("""{"amountMinor":1}""")]
    [InlineData("""{"amountMinor":1,"currency":"USD"}""")]
    [InlineData("""{"amountMinor":0,"currency":"BRL"}""")]
    [InlineData("""{"amountMinor":-1,"currency":"BRL"}""")]
    [InlineData("""{"amountMinor":1.5,"currency":"BRL"}""")]
    [InlineData("""{"amountMinor":"1","currency":"BRL"}""")]
    public async Task RefundRejectsInvalidBody(string body)
    {
        using var response = await PostRefund(_capturedPayment, body: body);
        await AssertProblem(response, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task RefundRequiresJsonContentType()
    {
        using var response = await PostRefund(_capturedPayment, contentType: "text/plain");
        await AssertProblem(response, HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefundRejectsBodiesOver16KiB(bool chunked)
    {
        using var response = await PostRefund(_capturedPayment, body: RefundBody.PadLeft(16 * 1024 + 1),
            chunked: chunked);
        await AssertProblem(response, HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task RefundAcceptsAndReplaysThenRejectsAChangedAmountAndAnExcessReservation()
    {
        using var accepted = await PostRefund(_capturedPayment, token: "refund-only",
            body: RefundBody.PadLeft(16 * 1024));
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var refund = await ReadJson(accepted);
        var id = refund.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal("requested", refund.GetProperty("state").GetString());
        Assert.Equal(2, refund.EnumerateObject().Count());
        Assert.Equal($"/v1/refunds/{id}", accepted.Headers.Location?.OriginalString);

        using var replay = await PostRefund(_capturedPayment, body: """{"currency":"BRL","amountMinor":30000}""");
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal(accepted.Headers.Location, replay.Headers.Location);
        Assert.Equal(await accepted.Content.ReadAsStringAsync(), await replay.Content.ReadAsStringAsync());

        using var conflict = await PostRefund(_capturedPayment, body: RefundBody.Replace("30000", "1"));
        await AssertProblem(conflict, HttpStatusCode.Conflict);
        using var exceeds = await PostRefund(_capturedPayment, keys: ["remainder"],
            body: RefundBody.Replace("30000", "20001"));
        await AssertProblem(exceeds, HttpStatusCode.UnprocessableEntity);
        using var remainder = await PostRefund(_capturedPayment, keys: ["remainder"],
            body: RefundBody.Replace("30000", "20000"));
        Assert.Equal(HttpStatusCode.Accepted, remainder.StatusCode);
    }

    [Fact]
    public async Task RefundRejectsUncapturedPayment()
    {
        using var response = await PostRefund(_uncapturedPayment);
        await AssertProblem(response, HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task RefundRoutesHideCrossTenantObjectsAndGetReturnsCurrentState()
    {
        using var hiddenPost = await PostRefund(_capturedPayment, token: "tenant-b", spoofTenant: true);
        using var missingPost = await PostRefund(Guid.NewGuid(), token: "tenant-b");
        await AssertProblem(hiddenPost, HttpStatusCode.NotFound);
        await AssertProblem(missingPost, HttpStatusCode.NotFound);
        Assert.Equal(await missingPost.Content.ReadAsStringAsync(), await hiddenPost.Content.ReadAsStringAsync());

        using var accepted = await PostRefund(_capturedPayment);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var id = (await ReadJson(accepted)).GetProperty("id").GetGuid();
        _refunds.MoveToProcessing(id);

        using var get = await GetRefund(id, "read-only");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        var current = await ReadJson(get);
        Assert.Equal(id, current.GetProperty("id").GetGuid());
        Assert.Equal("processing", current.GetProperty("state").GetString());
        Assert.Equal(2, current.EnumerateObject().Count());

        using var replay = await PostRefund(_capturedPayment);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal(await accepted.Content.ReadAsStringAsync(), await replay.Content.ReadAsStringAsync());

        using var forbidden = await GetRefund(id, "refund-only");
        await AssertProblem(forbidden, HttpStatusCode.Forbidden);
        using var hidden = await GetRefund(id, "tenant-b");
        using var missing = await GetRefund(Guid.NewGuid(), "tenant-b");
        await AssertProblem(hidden, HttpStatusCode.NotFound);
        await AssertProblem(missing, HttpStatusCode.NotFound);
        Assert.Equal(await missing.Content.ReadAsStringAsync(), await hidden.Content.ReadAsStringAsync());
    }

    private async Task<HttpResponseMessage> PostRefund(Guid paymentId, string? token = "tenant-a",
        string[]? keys = null, string body = RefundBody, string contentType = "application/json", bool chunked = false,
        bool spoofTenant = false)
    {
        using var request = Request(HttpMethod.Post, $"/v1/payments/{paymentId}/refunds", token);
        request.Headers.TryAddWithoutValidation("Idempotency-Key", keys ?? ["refund-key"]);
        if (spoofTenant)
        {
            request.Headers.Add("X-Tenant-Id", Credentials.TenantA.Value.ToString());
            body = body.Replace("}", $",\"tenantId\":\"{Credentials.TenantA.Value}\"}}");
        }

        request.Content = new StringContent(body, Encoding.UTF8, contentType);
        if (chunked)
            request.Headers.TransferEncodingChunked = true;
        return await _http.SendAsync(request);
    }

    private async Task<HttpResponseMessage> GetRefund(Guid id, string? token)
    {
        using var request = Request(HttpMethod.Get, $"/v1/refunds/{id}", token);
        return await _http.SendAsync(request);
    }

    private sealed class RefundPorts(Guid capturedPayment, Guid uncapturedPayment) : IRefundRequester, IRefundReader
    {
        private readonly Dictionary<string, (Money Amount, Guid Id)> _requests = [];
        private readonly Dictionary<Guid, RefundStatus> _statuses = [];
        public int Count => _requests.Count;

        public Task<RefundRequestResult> RequestAsync(TenantId tenantId, Guid paymentId, Money amount,
            string idempotencyKey, CancellationToken cancellationToken)
        {
            if (tenantId != Credentials.TenantA || (paymentId != capturedPayment && paymentId != uncapturedPayment))
                return Task.FromResult(new RefundRequestResult(RefundRequestOutcome.PaymentNotFound));
            if (_requests.TryGetValue(idempotencyKey, out var previous))
                return Task.FromResult(paymentId == capturedPayment && amount == previous.Amount
                    ? new RefundRequestResult(RefundRequestOutcome.Accepted, previous.Id)
                    : new RefundRequestResult(RefundRequestOutcome.Conflict));
            if (paymentId == uncapturedPayment)
                return Task.FromResult(new RefundRequestResult(RefundRequestOutcome.PaymentNotEligible));
            if (amount.AmountMinor > 50000 - _requests.Values.Sum(entry => entry.Amount.AmountMinor))
                return Task.FromResult(new RefundRequestResult(RefundRequestOutcome.InsufficientBalance));

            var id = Guid.NewGuid();
            _requests.Add(idempotencyKey, (amount, id));
            _statuses.Add(id, new(id, tenantId, RefundState.Requested));
            return Task.FromResult(new RefundRequestResult(RefundRequestOutcome.Accepted, id));
        }

        public Task<RefundStatus?> FindAsync(TenantId tenantId, Guid refundId, CancellationToken cancellationToken) =>
            Task.FromResult(_statuses.TryGetValue(refundId, out var status) && tenantId == status.TenantId
                ? status : null);

        internal void MoveToProcessing(Guid id) =>
            _statuses[id] = _statuses[id] with { State = RefundState.Processing };
    }
}
