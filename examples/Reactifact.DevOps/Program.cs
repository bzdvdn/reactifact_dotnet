using Microsoft.Extensions.DependencyInjection;
using Reactifact;
using Reactifact.AI;
using Reactifact.DevOps;

if (args.Contains("web", StringComparer.OrdinalIgnoreCase))
{
    var url = args.FirstOrDefault(argument => argument.StartsWith("--url=", StringComparison.Ordinal))?[6..]
              ?? "http://127.0.0.1:5081";
    await using var web = DevOpsServer.BuildWebApplication(url);
    Console.WriteLine($"DevOps assistant web UI: {url}");
    Console.WriteLine("Endpoints: POST /chat, GET /chat/history/{sessionId}, GET /ui, GET /traces, GET /contracts");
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
var app = DevOpsFlow.BuildApplication(services);

var requests = new[]
{
    "pods are crashlooping in production",
    "gitlab pipeline failed in project-42",
    "ansible playbook failed in inventory-prod",
};

foreach (var text in requests)
{
    var result = await app.RunAsync(new UserRequest(text));
    var reply = result.Require<FinalReply>();
    var report = result.Require<InvestigationReport>();
    Console.WriteLine($"request: {text}");
    Console.WriteLine($"  domain:  {report.Data.Domain} (target: {DevOpsDomain.Route(new UserRequest(text)).Target})");
    Console.WriteLine($"  reply:   {reply.Data.Text}");
    Console.WriteLine($"  trace:   {string.Join(" -> ", result.Trace!.Spans.Select(span => span.Node))}");
    Console.WriteLine($"  hash:    {result.Hash}");
    Console.WriteLine();
}

Console.WriteLine("Wiring contract:");
Console.WriteLine(app.Pipeline.WiringJson());
