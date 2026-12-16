using Triway.Pay.Lab;

if (args.Contains("list"))
{
    foreach (var s in CenarioRegistry.All)
        Console.WriteLine($"{s.Id}  {s.Nome}{(s.RequerPspLocal ? "  [requer PSP local]" : "")}");
    return 0;
}

try
{
    var only = args.Where(a => a != "run").Select(a => a.ToUpperInvariant()).ToList();
    var options = LabOptions.FromEnvironment(only, Environment.GetEnvironmentVariable);
    return await LabApp.RunAsync(options, Console.Out, CancellationToken.None);
}
catch (LabConfigurationException exception)
{
    Console.Error.WriteLine("Configuracao invalida: " + exception.Message);
    return 2;
}
