using Reactifact;
using Reactifact.AI;
using Reactifact.DevOps;
using Reactifact.Logging;

DotEnv.Load();

if (HasArg(args, "web", "--web"))
{
    var url = args.FirstOrDefault(argument => argument.StartsWith("--url=", StringComparison.Ordinal))?[6..]
              ?? "http://127.0.0.1:5081";
    var dataDir = args.FirstOrDefault(argument => argument.StartsWith("--data=", StringComparison.Ordinal))?[7..]
                  ?? Environment.GetEnvironmentVariable("DEVOPS_DATA_DIR");
    await using var web = DevOpsServer.BuildWebApplication(url, dataDir: dataDir);
    Console.WriteLine($"DevOps assistant web UI: {url}");
    Console.WriteLine("Endpoints: POST /chat, POST /api/chat/stream, GET /api/runs/{sessionId}, GET /traces, /sessions, /hitl, /contracts, POST /api/evals/run");
    await web.RunAsync();
    return;
}

using var logging = ReactifactLogging.ConfigureFromEnvironment();

if (HasArg(args, "safety", "--safety"))
{
    await DevOpsSafetyDemo.RunAsync();
    return;
}

if (HasArg(args, "catalog", "--catalog"))
{
    await DevOpsCatalogDemo.RunAsync();
    return;
}

if (HasArg(args, "branches", "--branches"))
{
    await DevOpsBranchesDemo.RunAsync();
    return;
}

if (HasArg(args, "online-eval", "--online-eval", "onlineeval"))
{
    await DevOpsOnlineEval.RunAsync();
    return;
}

var llmSpec = LLMSpec.DetectEnvironment();
var provider = llmSpec?.Build(onError: error =>
    Console.WriteLine($"LLM unavailable ({error.Reason}); using deterministic routing."));
if (provider is not null)
{
    Console.WriteLine($"LLM: {llmSpec!.Describe().Provider}/{llmSpec.Model ?? "(default model)"}");
}
var user = args.FirstOrDefault(argument => argument.StartsWith("--user=", StringComparison.Ordinal))?[7..]
           ?? Environment.GetEnvironmentVariable("DEVOPS_USER")
           ?? "admin1";
var memoryDir = args.FirstOrDefault(argument => argument.StartsWith("--data=", StringComparison.Ordinal))?[7..];

if (HasArg(args, "chat", "--chat"))
{
    await RunChatAsync(provider, user, memoryDir);
    return;
}

var app = DevOpsFlow.BuildApplication(provider, user, memoryDir);
var requests = new[]
{
    "pods are crashlooping in production",
    "gitlab pipeline failed in project-42",
    "ansible playbook failed in inventory-prod",
};
foreach (var text in requests)
{
    Console.WriteLine($"request: {text}");
    var reply = await ReplyOnceAsync(app, text, $"{user}:demo");
    Console.WriteLine($"  waiting: {reply.Waiting}");
    Console.WriteLine($"  reply:   {reply.Reply}");
    if (reply.PendingQuestion is not null)
    {
        Console.WriteLine($"  question:{reply.PendingQuestion}");
    }
    Console.WriteLine();
}

async Task RunChatAsync(ILLMProvider? activeProvider, string activeUser, string? dir)
{
    var resources = DevOpsResources.Build(activeProvider, activeUser, dir);
    var chat = new Chat(DevOpsFlow.BuildApplication(resources), new ChatConfig
    {
        Store = new FileSessionStore(Path.Combine(dir ?? Path.Combine(Directory.GetCurrentDirectory(), "sessions"), activeUser)),
        SeedFactory = (message, sessionId) => DevOpsChat.Seed(message, sessionId, resources),
        PendingAnswerFactory = DevOpsChat.PendingAnswer,
        ReplyFactory = DevOpsChat.Reply,
        DataFactory = DevOpsChat.State,
        HistoryFactory = DevOpsChat.State,
        Memory = new ChatMemory { MessageTypes = [typeof(UserMsg), typeof(ChatReply)], Keep = 500 },
    });
    var sessionId = $"{activeUser}:cli";
    Console.WriteLine($"User: {activeUser} · session: {sessionId}");
    Console.WriteLine("I'll help with k8s, GitLab, Ansible. Commands: exit, quit, new.\n");
    while (true)
    {
        Console.Write("You: ");
        string? text;
        try
        {
            text = Console.ReadLine();
        }
        catch (IOException)
        {
            break;
        }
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
            else if (item.Kind == ChatEventKind.Tool)
            {
                Console.WriteLine($"   ⚙ {item.Message}");
            }
            else if (item.Kind == ChatEventKind.Message && item.Result is { } result)
            {
                Console.WriteLine($"\n{result.Reply}\n");
            }
        }
    }
}

static async Task<TurnView> ReplyOnceAsync(Application application, string message, string sessionId)
{
    var store = new InMemorySessionStore();
    var chat = new Chat(application, new ChatConfig
    {
        Store = store,
        SeedFactory = (text, sid) => new UserMsg(text, sid),
        PendingAnswerFactory = DevOpsChat.PendingAnswer,
        ReplyFactory = DevOpsChat.Reply,
        DataFactory = DevOpsChat.State,
        HistoryFactory = DevOpsChat.State,
    });
    var turn = await chat.InvokeAsync(message, sessionId);
    return new TurnView(turn.Reply, turn.Waiting, turn.PendingQuestion);
}

static bool HasArg(string[] arguments, params string[] names) =>
    arguments.Any(argument => names.Contains(argument, StringComparer.OrdinalIgnoreCase));

internal sealed record TurnView(string Reply, bool Waiting, string? PendingQuestion);
