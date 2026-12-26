using Reactifact;
using Reactifact.AI;

namespace Reactifact.Support;

/// <summary>Console entry modes: deterministic demo, optional LLM prose and web host launch.</summary>
public static class SupportCli
{
    /// <summary>Runs the requested CLI mode and returns a process exit code.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        DotEnv.Load();
        var mode = args.FirstOrDefault(argument => !argument.StartsWith("--", StringComparison.Ordinal)) ?? "demo";
        if (string.Equals(mode, "web", StringComparison.OrdinalIgnoreCase) ||
            args.Contains("--web", StringComparer.OrdinalIgnoreCase))
        {
            var url = args.FirstOrDefault(argument => argument.StartsWith("--url=", StringComparison.Ordinal))?[6..]
                      ?? "http://127.0.0.1:5080";
            await using var web = SupportServer.BuildWebApplication(url: url);
            Console.WriteLine($"Northstar Support web UI: {url}");
            Console.WriteLine("Endpoints: POST /chat, GET /chat/history/{sessionId}, GET /api/support/receipt/{sessionId}, GET /traces, /sessions, /hitl, /contracts");
            await web.RunAsync();
            return 0;
        }

        ILLMProvider? provider = null;
        if (args.Contains("--llm"))
        {
            var spec = LLMSpec.DetectEnvironment();
            if (spec is null)
            {
                Console.WriteLine("No LLM configured (set AI_* / OPENAI_* / OPENROUTER_*); using deterministic prose.\n");
            }
            else
            {
                provider = spec.Build(onError: error =>
                    Console.WriteLine($"LLM unavailable ({error.Reason}); using deterministic prose.\n"));
            }
        }

        var traceStore = new InMemoryTraceStore();
        var app = SupportFlow.BuildApplication(provider: provider, traceStore: traceStore);
        var scenarios = new (string Label, string Text)[]
        {
            ("auto refund", "My AeroPress arrived cracked. Order ORD-1042 — can I get a refund?"),
            ("manager approval", "I'd like a refund for ORD-2087."),
            ("outside window", "I want to return ORD-3301, it's been a while."),
            ("not delivered", "Can I refund ORD-4410?"),
            ("unknown order", "Please refund ORD-9999."),
        };

        Console.WriteLine("Northstar Support — typed refund agent");
        Console.WriteLine($"prose: {(provider is null ? "none (deterministic)" : "configured provider")}");
        Console.WriteLine("refunds: computed in C#, never by the model\n");
        foreach (var (label, text) in scenarios)
        {
            var context = new Context();
            context.Create(SupportChat.Seed(text));
            var result = await app.RunAsync(context);
            Console.WriteLine($"[{label}]");
            Console.WriteLine($"  reply: {SupportChat.TerminalReply(context)}");
            if (context.LatestPendingQuestion() is { } pending)
            {
                Console.WriteLine("  waiting: manager approval");
                context.ResolveQuestion(pending.Id, new ApprovalDecision(true, "demo approval"));
                result = await app.RunAsync(context);
                Console.WriteLine($"  approved reply: {SupportChat.TerminalReply(context)}");
            }
            var replyArtifact = result.Context.Latest<Reply>();
            if (replyArtifact is not null)
            {
                var reply = replyArtifact.Data;
                Console.WriteLine(
                    $"  outcome: approved={reply.Approved} escalated={reply.Escalated} amount={SupportFlow.Money(reply.Amount, reply.Currency)}");
                Console.WriteLine($"  citations: {string.Join(", ", reply.Citations)}");
                foreach (var line in SupportReceipt.Summary(SupportReceipt.Build(result.Context, replyArtifact)))
                {
                    Console.WriteLine($"  receipt: {line}");
                }
            }
            Console.WriteLine();
        }
        Console.WriteLine($"trace store: {traceStore.List().Count} run(s)");
        return 0;
    }
}
