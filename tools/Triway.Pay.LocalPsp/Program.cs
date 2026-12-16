using Triway.Pay.LocalPsp;

await using var app = Simulator.Build(args);
await app.RunAsync();
