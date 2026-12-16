using System.Diagnostics;

namespace Triway.Pay.Lab;

public sealed class LabRunner(InvariantVerifier verifier)
{
    public async Task<LabReport> RunAsync(IEnumerable<ICenario> scenarios, Func<CenarioContexto> context, bool localPsp, CancellationToken ct)
    {
        var results = new List<ScenarioResult>();
        foreach (var scenario in scenarios)
        {
            if (scenario.RequerPspLocal && !localPsp)
            {
                results.Add(new(scenario.Id, scenario.Nome, [], [], TimeSpan.Zero,
                    "requer Host com PSP local (LAB_LOCAL_PSP=1 apos scripts/lab-up.ps1)"));
                continue;
            }
            var clock = Stopwatch.StartNew();
            var ctx = context();
            var recorder = new Recorder();
            try
            {
                await scenario.ExecutarAsync(ctx, recorder, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                recorder.Check("cenario terminou sem excecao", false, exception.GetType().Name + ": " + exception.Message);
            }
            var invariants = await verifier.VerifyAsync(ctx.Tenants.ToArray(), ct);
            results.Add(new(scenario.Id, scenario.Nome, recorder.Checks, invariants, clock.Elapsed));
        }
        return new(results);
    }
}
