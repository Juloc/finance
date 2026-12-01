// The entry point: the host (FinanzenHost.cs) as every app of 1.0 has it.
var app = Finance.FinanzenHost.Build(args);
await Finance.FinanzenHost.StartAsync(app);
await app.WaitForShutdownAsync();
return 0;

public partial class Program;
