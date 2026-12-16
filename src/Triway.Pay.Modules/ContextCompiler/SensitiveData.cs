using System.Text.RegularExpressions;

namespace Triway.Pay.Modules.ContextCompiler;

internal static class SensitiveData
{
    private static readonly Regex Pattern = new(
        @"\b(?:bearer\s+|(?:tpk|sk|pk|api[_-]?key|token|ghp|gho|xox[baprs])[-_:=]\s*)[\w./+=~-]+" +
        @"|\bAKIA[0-9A-Z]{16}\b|\beyJ[\w-]+\.[\w-]+\.[\w-]+|\bgithub_pat_\w+" +
        @"|-----BEGIN [A-Z ]*PRIVATE KEY-----|\b(?:password|passwd|secret)\s*[:=]\s*\S+" +
        @"|[\w.%+-]+@[\w.-]+\.[\p{L}]{2,}" +
        @"|(?:\d[\s.\-/_\u200B\u00A0]*){10,}\d",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static bool Contains(string text) => Pattern.IsMatch(text);
    public static string Redact(string text) => Pattern.Replace(text, "[REDACTED]");
}
