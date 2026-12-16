using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Triway.Pay.Modules.Reconciliation.Application;
using Triway.Pay.Modules.Reconciliation.Domain;

namespace Triway.Pay.Modules.Reconciliation.Adapters;

public sealed class SyntheticCsvReader : IStatementReader
{
    private const int MaxRows = 10_000;
    private const int MaxField = 64;
    private const string Header = "version,provider,from,to,reference,date,currency,amount_minor,total_minor";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public Result<Statement, ImportError> Read(Guid tenantId, ReadOnlySpan<byte> content)
    {
        if (tenantId == Guid.Empty) return Fail(ImportFailure.InvalidTenant, 1);
        if (content.Length > IStatementReader.MaxBytes) return Fail(ImportFailure.ByteLimit, 1);

        var bytes = content.ToArray();
        var fingerprint = Convert.ToHexString(SHA256.HashData(bytes));
        var lines = ImmutableArray.CreateBuilder<StatementLine>();
        var totals = ImmutableDictionary.CreateBuilder<string, long>();
        (string Provider, DateOnly From, DateOnly To) metadata = default;
        ReadOnlySpan<byte> remaining = bytes;
        var number = 0;
        while (!remaining.IsEmpty)
        {
            number++;
            if (number > MaxRows + 1) return Fail(ImportFailure.RowLimit, number);
            var end = remaining.IndexOf((byte)'\n');
            var row = end < 0 ? remaining : remaining[..end];
            remaining = end < 0 ? [] : remaining[(end + 1)..];
            if (end >= 0 && row.EndsWith("\r"u8)) row = row[..^1];
            if (row.Length > 9 * MaxField + 8) return Fail(ImportFailure.FieldLimit, number);

            string text;
            try { text = Utf8.GetString(row); }
            catch (DecoderFallbackException) { return Fail(ImportFailure.Encoding, number); }

            if (number == 1)
            {
                if (text != Header) return Fail(ImportFailure.Header, 1);
                continue;
            }

            var fields = text.Split(',');
            if (fields.Length != 9 || fields[0] != "1") return Fail(ImportFailure.MalformedRow, number);
            if (fields.Any(f => f.Length > MaxField)) return Fail(ImportFailure.FieldLimit, number);
            var currency = fields[6];
            if (!Token(fields[1]) || !Token(fields[4]) || currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
                return Fail(ImportFailure.MalformedRow, number);
            if (!Date(fields[2], out var from) || !Date(fields[3], out var to) ||
                !Date(fields[5], out var date) || date < from || date > to)
                return Fail(ImportFailure.InvalidPeriod, number);
            if (!Amount(fields[7], out var amount) || amount == 0 || !Amount(fields[8], out var total))
                return Fail(ImportFailure.InvalidAmount, number);

            if (number == 2) metadata = (fields[1], from, to);
            if (metadata != (fields[1], from, to) || totals.TryGetValue(currency, out var prior) && prior != total)
                return Fail(ImportFailure.InconsistentMetadata, number);

            totals[currency] = total;
            lines.Add(new(fields[4], date, currency, amount, new(fingerprint, number)));
        }

        if (lines.Count == 0) return Fail(ImportFailure.MissingRows, number + 1);
        return Statement.Create(tenantId, fingerprint, metadata.Provider!,
            metadata.From, metadata.To, lines.ToImmutable(), totals.ToImmutable());
    }

    private static bool Token(string value) => value.Length > 0 && char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private static bool Date(string text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static bool Amount(string text, out long amount) =>
        long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out amount) &&
        amount.ToString(CultureInfo.InvariantCulture) == text;

    private static Result<Statement, ImportError> Fail(ImportFailure failure, int line) =>
        Result<Statement, ImportError>.Failure(new(failure, line));
}
