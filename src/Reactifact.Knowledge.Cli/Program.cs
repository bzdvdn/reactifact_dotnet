using Reactifact.Knowledge.Cli;
using Reactifact.Logging;

using var logging = ReactifactLogging.ConfigureFromEnvironment();
return await KnowledgeCliApp.RunAsync(args, Console.Out, Console.Error, CancellationToken.None);
