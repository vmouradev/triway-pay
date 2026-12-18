using System.Text.RegularExpressions;
using static Triway.Pay.LocalPsp.Simulator;

namespace Triway.Pay.LocalPsp;

internal sealed class Account(Guid account, WebhookSender? sender)
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, Operation> operationsById = [];
    private readonly Dictionary<string, Operation> byKey = [];
    private readonly Dictionary<string, Operation> byExternal = [];

    internal long AppliedEffects
    {
        get
        {
            lock (gate)
                return operationsById.Values.LongCount(item => item.Status == "captured");
        }
    }

    public IResult Submit(string? key, Payment body, string? captureId)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Contains(',') || !Valid(body.ExternalReference))
            return Error(400, "invalid_key");

        lock (gate)
        {
            if (byKey.TryGetValue(key, out var previous))
                return previous.Body == body && previous.CaptureId == captureId
                    ? previous.Replay() : Error(422, "key_conflict");
            if (body.AmountMinor <= 0 || body.Currency != "BRL")
                return Error(400, "invalid_amount");
            if (byExternal.ContainsKey(body.ExternalReference))
                return Error(409, "duplicate");

            var status = (body.AmountMinor % 100) switch
            {
                1 => "declined",
                2 => "pending",
                3 or 4 => "timeout",
                _ => "captured"
            };
            if (captureId != null)
            {
                if (!operationsById.TryGetValue(captureId, out var capture) || capture.CaptureId != null ||
                    capture.Status != "captured" || body.AmountMinor > capture.Remaining)
                    status = "declined";
                else if (status != "declined" && body.AmountMinor % 100 != 4)
                    capture.Remaining -= body.AmountMinor;
            }

            var operation = new Operation(body, captureId, status);
            operationsById.Add(operation.Id, operation);
            byKey.Add(key, operation);
            byExternal.Add(body.ExternalReference, operation);
            if (status == "timeout")
                sender?.Notify(account, body.ExternalReference);
            return operation.Replay();
        }
    }

    public IResult Find(string key, bool byId)
    {
        if (!Valid(key))
            return Error(400, "invalid_reference");
        lock (gate)
            return (byId ? operationsById : byExternal).TryGetValue(key, out var item)
                ? item.Current() : Error(404, "not_found");
    }

    public IResult Confirm(string id)
    {
        lock (gate)
        {
            if (!operationsById.TryGetValue(id, out var item))
                return Error(404, "not_found");
            if (item.Status != "pending")
                return Error(409, "not_pending");
            item.Status = "captured";
            sender?.Notify(account, item.Body.ExternalReference);
            return item.Current();
        }
    }

    private static bool Valid(string? key) => key != null && Regex.IsMatch(key, @"\A[A-Za-z0-9_.-]{1,64}\z");

    private sealed class Operation(Payment body, string? captureId, string initial)
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public Payment Body { get; } = body;
        public string? CaptureId { get; } = captureId;
        public long Remaining { get; set; } = body.AmountMinor;
        public string Status { get; set; } = initial == "timeout"
            ? body.AmountMinor % 100 == 3 ? "captured" : "declined"
            : initial;

        public IResult Replay() => initial == "timeout" ? Error(504, "timeout") : Result(initial);
        public IResult Current() => Result(Status);
        private IResult Result(string status) => Results.Ok(new
        {
            Id, status, Body.ExternalReference, Body.AmountMinor, Body.Currency, CaptureId
        });
    }
}
