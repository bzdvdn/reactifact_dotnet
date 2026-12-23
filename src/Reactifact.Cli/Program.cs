using Reactifact.Cli;
using Reactifact.Logging;

using var logging = ReactifactLogging.ConfigureFromEnvironment();
return await CliApp.RunAsync(args, Console.Out, Console.Error, Console.In);
