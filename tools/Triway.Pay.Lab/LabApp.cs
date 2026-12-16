namespace Triway.Pay.Lab;

public static class LabApp
{
    /// <summary>0 = todos PASS, 1 = alguma falha, 2 = ambiente indisponivel ou configuracao invalida.</summary>
    public static async Task<int> RunAsync(LabOptions options, TextWriter output, CancellationToken ct)
    {
        options.EnsureLoopback();
        var chosen = CenarioRegistry.All.Where(s => options.Only.Count == 0 || options.Only.Contains(s.Id)).ToList();
        if (chosen.Count == 0)
        {
            output.WriteLine("Nenhum cenario corresponde ao filtro.");
            return 2;
        }
        using var http = new HttpClient { BaseAddress = options.BaseUrl, Timeout = TimeSpan.FromSeconds(60) };
        try
        {
            using var ready = await http.GetAsync("/health/ready", ct);
            if (!ready.IsSuccessStatusCode)
                throw new HttpRequestException($"status {(int)ready.StatusCode}");
        }
        catch (HttpRequestException exception)
        {
            output.WriteLine($"Host indisponivel em {options.BaseUrl} ({exception.Message}). Suba o ambiente com scripts/lab-up.ps1.");
            return 2;
        }

        await using var provisioner = new Provisioner(options.WriteConnection);
        await using var rows = new NpgsqlRowSource(options.ReadConnection ?? options.WriteConnection);
        var runner = new LabRunner(new InvariantVerifier(rows));
        try
        {
            var report = await runner.RunAsync(chosen, () => new CenarioContexto(http, provisioner, rows, options),
                options.LocalPsp, ct);
            output.Write(report.Render());
            return report.ExitCode;
        }
        finally
        {
            await provisioner.RevokeIssuedAsync(ct);
        }
    }
}
