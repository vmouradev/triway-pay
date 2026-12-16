using System.Text;

namespace Triway.Pay.Lab;

public sealed record CheckResult(string Name, bool Passed, string Evidence);

/// <summary>Coleta as verificações de um cenário. Nada aqui deve conter token, segredo ou dado pessoal.</summary>
public sealed class Recorder
{
    private readonly List<CheckResult> _checks = [];
    public IReadOnlyList<CheckResult> Checks => _checks;

    public void Check(string name, bool passed, string evidence = "") => _checks.Add(new(name, passed, evidence));

    public void Equal<T>(string name, T expected, T actual) =>
        Check(name, EqualityComparer<T>.Default.Equals(expected, actual), $"esperado={expected} obtido={actual}");

    public static string Short(Guid id) => id.ToString("N")[..8];
}

public sealed record ScenarioResult(string Id, string Name, IReadOnlyList<CheckResult> Checks,
    IReadOnlyList<InvariantResult> Invariants, TimeSpan Elapsed, string? Skipped = null)
{
    public bool Passed => Skipped is null && Checks.All(c => c.Passed) && Invariants.All(i => i.Passed);
}

public sealed class LabReport(IReadOnlyList<ScenarioResult> scenarios)
{
    public IReadOnlyList<ScenarioResult> Scenarios { get; } = scenarios;
    public int ExitCode => Scenarios.Any(s => s.Skipped is null && !s.Passed) ? 1 : 0;

    public string Render()
    {
        var text = new StringBuilder();
        foreach (var s in Scenarios)
        {
            if (s.Skipped is not null)
            {
                text.AppendLine($"[SKIP] {s.Id} {s.Name}: {s.Skipped}");
                continue;
            }
            text.AppendLine($"[{(s.Passed ? "PASS" : "FAIL")}] {s.Id} {s.Name} ({s.Elapsed.TotalSeconds:0.0}s)");
            foreach (var c in s.Checks)
                text.AppendLine($"    {(c.Passed ? "ok  " : "FAIL")} {c.Name}{(c.Evidence.Length > 0 && !c.Passed ? " | " + c.Evidence : "")}");
            var broken = s.Invariants.Where(i => !i.Passed).ToList();
            if (broken.Count == 0 && s.Invariants.Count > 0)
                text.AppendLine($"    ok   invariantes {s.Invariants.Count}/{s.Invariants.Count} ({string.Join(" ", s.Invariants.Select(i => i.Definition.Id))})"
                    + string.Concat(s.Invariants.Where(i => i.Evidence.Length > 0).Select(i => $" | {i.Definition.Id}: {i.Evidence}")));
            foreach (var i in broken)
                text.AppendLine($"    FAIL invariante {i.Definition.Id} {i.Definition.Name} | {i.Evidence}");
        }
        var run = Scenarios.Where(s => s.Skipped is null).ToList();
        text.AppendLine($"Resumo: {run.Count(s => s.Passed)}/{run.Count} cenarios PASS, {Scenarios.Count - run.Count} SKIP. Codigo de saida {ExitCode}.");
        return text.ToString();
    }
}
