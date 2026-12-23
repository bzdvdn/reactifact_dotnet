using Reactifact;
using Reactifact.DevOps;

using var services = DevOpsFlow.BuildServices();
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
