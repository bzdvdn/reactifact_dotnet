using Reactifact;
using Reactifact.AI;
using Reactifact.Knowledge;
using Reactifact.Logging;

namespace Reactifact.KnowledgeExample;

/// <summary>Console entry modes: demo, terminal chat, retrieval eval and web host launch.</summary>
public static class KnowledgeCli
{
    /// <summary>Runs the requested CLI mode and returns a process exit code.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        DotEnv.Load();

        if (args.Contains("web", StringComparer.OrdinalIgnoreCase))
        {
            var url = args.FirstOrDefault(argument => argument.StartsWith("--url=", StringComparison.Ordinal))?[6..]
                      ?? "http://127.0.0.1:5082";
            var webDocs = args.FirstOrDefault(argument => argument.StartsWith("--docs=", StringComparison.Ordinal))?[7..];
            var dataDir = args.FirstOrDefault(argument => argument.StartsWith("--data=", StringComparison.Ordinal))?[7..]
                          ?? Environment.GetEnvironmentVariable("KNOWLEDGE_DATA");
            await using var web = KnowledgeServer.BuildWebApplication(url, webDocs, dataDir);
            Console.WriteLine($"Knowledge assistant web UI: {url}");
            Console.WriteLine("Endpoints: POST /api/chat/stream, GET /api/runs/{sessionId}, /traces, /knowledge/, /contracts");
            await web.RunAsync();
            return 0;
        }

        using var logging = ReactifactLogging.ConfigureFromEnvironment();
        var docs = args.FirstOrDefault(argument => argument.StartsWith("--docs=", StringComparison.Ordinal))?[7..];
        var data = args.FirstOrDefault(argument => argument.StartsWith("--data=", StringComparison.Ordinal))?[7..]
                   ?? Environment.GetEnvironmentVariable("KNOWLEDGE_DATA");

        if (args.Contains("eval", StringComparer.OrdinalIgnoreCase))
        {
            var ok = await KnowledgeEvalDemo.RunAsync(Console.Out);
            return ok ? 0 : 1;
        }

        var backend = KnowledgeBackend.Build(docs: docs, dataDir: data);
        var spec = LLMSpec.DetectEnvironment();
        var provider = spec?.Build(onError: error =>
            Console.WriteLine($"LLM unavailable ({error.Reason}); using deterministic fallbacks."));

        if (args.Contains("chat", StringComparer.OrdinalIgnoreCase))
        {
            await backend.EnsureReadyAsync();
            var sessionDir = Path.Combine(data ?? Path.Combine(Directory.GetCurrentDirectory(), ".knowledge"), "sessions");
            var store = new FileSessionStore(sessionDir);
            var chat = KnowledgeAssistant.BuildChat(store, provider, backend);
            const string sessionId = "knowledge";
            var history = await chat.HistoryAsync(sessionId);
            Console.WriteLine("I'll answer from the local docs and the CSV cost table.\n");
            while (true)
            {
                Console.Write("You: ");
                var text = Console.ReadLine();
                if (text is null)
                {
                    break;
                }
                text = text.Trim();
                if (text.Length == 0)
                {
                    continue;
                }
                if (text is "exit" or "quit")
                {
                    break;
                }
                if (text == "new")
                {
                    await chat.DeleteSessionAsync(sessionId);
                    Console.WriteLine("New session.\n");
                    continue;
                }
                await foreach (var item in chat.StreamAsync(text, sessionId))
                {
                    if (item.Kind == ChatEventKind.Status)
                    {
                        Console.WriteLine($"   {item.Message}");
                    }
                    else if (item.Kind == ChatEventKind.Message && item.Result is { } turnResult)
                    {
                        Console.WriteLine($"\nAnswer:\n{turnResult.Reply}");
                        if (turnResult.Data is IDictionary<string, object?> dataMap &&
                            dataMap.TryGetValue("sources", out var sources) && sources is IReadOnlyList<string> list &&
                            list.Count > 0)
                        {
                            Console.WriteLine("Sources:");
                            foreach (var source in list)
                            {
                                Console.WriteLine($"  • {source}");
                            }
                        }
                    }
                }
            }
            return 0;
        }

        await backend.EnsureReadyAsync();
        var app = KnowledgeAssistant.BuildApplication(provider, backend);
        const string question = "how much does gpu cost in total?";
        Console.WriteLine($"question: {question}");
        var result = await app.RunAsync(new UserQuery(question, "demo"));
        Console.WriteLine($"\nanswer:\n{KnowledgeAssistant.TerminalReply(result)}");
        if (KnowledgeAssistant.State(result) is IDictionary<string, object?> state)
        {
            if (state.TryGetValue("sources", out var sources) && sources is IReadOnlyList<string> sourceList)
            {
                Console.WriteLine("\nsources:");
                foreach (var source in sourceList)
                {
                    Console.WriteLine($"  • {source}");
                }
            }
            if (state.TryGetValue("calculations", out var calculations) &&
                calculations is IReadOnlyList<Dictionary<string, object?>> calcList)
            {
                foreach (var calculation in calcList)
                {
                    Console.WriteLine($"\ncalculation: {calculation["description"]} = {calculation["value"]}");
                }
            }
        }
        Console.WriteLine($"\nclaims: {result.Context.List<Claim>().Count}, traces: {result.Hash}");
        return 0;
    }
}
