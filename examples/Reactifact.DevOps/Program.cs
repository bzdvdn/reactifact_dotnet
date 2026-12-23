using Microsoft.Extensions.DependencyInjection;
using Reactifact;
using Reactifact.AI;
using Reactifact.DevOps;

DotEnv.Load();

if (args.Contains("web", StringComparer.OrdinalIgnoreCase) ||
    args.Contains("--web", StringComparer.OrdinalIgnoreCase))
{
    var url = args.FirstOrDefault(argument => argument.StartsWith("--url=", StringComparison.Ordinal))?[6..]
              ?? "http://127.0.0.1:5081";
    await using var web = DevOpsServer.BuildWebApplication(url);
    Console.WriteLine($"DevOps assistant web UI: {url}");
    Console.WriteLine("Endpoints: POST /chat, GET /chat/history/{sessionId}, GET /traces, /sessions, /hitl, /contracts");
    await web.RunAsync();
    return;
}

using var services = DevOpsFlow.BuildServices();
var resources = new RuntimeResources(services);
var tools = AgentTools.FromObject(
    new K8sTools(services.GetRequiredService<IK8sClient>()),
    resources);
Console.WriteLine($"tools: {string.Join(", ", tools.Select(tool => $"{tool.Name}(group={tool.Group}, approval={tool.RequiresApproval})"))}");
Console.WriteLine();
var llmSpec = LLMSpec.DetectEnvironment();
var provider = llmSpec?.Build(onError: error =>
    Console.WriteLine($"LLM unavailable ({error.Reason}); using deterministic routing."));
if (provider is not null)
{
    Console.WriteLine($"LLM: {llmSpec!.Describe().Provider}/{llmSpec.Model ?? "(default model)"}");
}
var app = provider is null
    ? DevOpsFlow.BuildApplication(services)
    : DevOpsFlow.BuildAgentApplication(services, provider);

var requests = new[]
{
    "pods are crashlooping in production",
    "gitlab pipeline failed in project-42",
    "ansible playbook failed in inventory-prod",
};

foreach (var text in requests)
{
    var result = await app.RunAsync(new UserRequest(text));
    var reply = result.Context.Latest<FinalReply>()?.Data;
    var report = result.Context.Latest<InvestigationReport>()?.Data;
    var pending = result.Context.LatestPendingQuestion();
    Console.WriteLine($"request: {text}");
    if (report is not null)
    {
        Console.WriteLine($"  domain:  {report.Domain} (target: {DevOpsDomain.Route(new UserRequest(text)).Target})");
    }
    if (pending is not null)
    {
        Console.WriteLine($"  waiting: {pending.Data.Question}");
    }
    if (reply is not null)
    {
        Console.WriteLine($"  reply:   {reply.Text}");
    }
    Console.WriteLine($"  trace:   {string.Join(" -> ", result.Trace!.Spans.Select(span => span.Node))}");
    Console.WriteLine($"  hash:    {result.Hash}");
    Console.WriteLine();
}

Console.WriteLine("Wiring contract:");
Console.WriteLine(app.Pipeline.WiringJson());
