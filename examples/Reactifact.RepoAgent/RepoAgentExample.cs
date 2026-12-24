using System.Text.Json;
using Reactifact;
using Reactifact.AI;

namespace Reactifact.RepoAgentExample;

/// <summary>
/// Coding agent behind a destructive-action approval gate: safe tools
/// (<c>read_file</c>, <c>run_tests</c>) run immediately; <c>git_commit</c> is
/// marked destructive/requires-approval so the runtime pauses with a
/// PendingQuestion and executes it only after human approval.
/// </summary>
public static class RepoAgentExample
{
    /// <summary>Repository tools exposed to the agent (local, no network/git).</summary>
    public sealed class RepoTools
    {
        private readonly string _repoRoot;

        /// <summary>Creates tools rooted at a sample repository directory.</summary>
        public RepoTools(string? repoRoot = null)
        {
            _repoRoot = Path.GetFullPath(repoRoot ?? FindRepoRoot());
        }

        /// <summary>Messages recorded by git_commit in memory.</summary>
        public List<string> Commits { get; } = [];

        /// <summary>Reads a file from the repository safely.</summary>
        [Tool(Name = "read_file", Description = "Read a file from the repository.")]
        public string ReadFile(string path)
        {
            var target = Path.GetFullPath(Path.Combine(_repoRoot, path));
            var rootWithSep = _repoRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!string.Equals(target, _repoRoot, StringComparison.Ordinal) &&
                !target.StartsWith(rootWithSep, StringComparison.Ordinal))
            {
                return "error: path is outside the repository";
            }
            return File.Exists(target) ? File.ReadAllText(target) : $"error: {path} not found";
        }

        /// <summary>Runs the repository tests and returns a short summary.</summary>
        [Tool(Name = "run_tests", Description = "Run the repository's test suite and return a short summary.")]
        public string RunTests() => "5 passed in 0.02s";

        /// <summary>Records a commit; destructive and gated by human approval.</summary>
        [Tool(Name = "git_commit", Description = "Commit the staged changes. Destructive — requires human approval.",
            Destructive = true, RequiresApproval = true)]
        public string GitCommit(string message)
        {
            Commits.Add(message);
            return $"committed: {message}";
        }
    }

    /// <summary>Builds the HITL tool-agent flow.</summary>
    public static Flow BuildFlow(ILLMProvider provider, RepoTools tools)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(tools);
        var flow = new Flow("repo");
        var ticket = flow.Input<Ticket>();
        var agent = flow.AddToolAgent(
            "repo",
            ticket,
            LLMTools.FromObject(tools),
            goal: value => value.Text,
            options: new ToolAgentOptions
            {
                Provider = provider,
                SystemPrompt = "You are a coding agent. Read files and run tests freely; commit only when the ticket asks you to.",
                Hitl = true,
            });
        var report = flow.Node<ChangeReport>(
            "report",
            ctx => new ChangeReport(
                ctx.Get<ToolAgentReply>("reply").Data.Text,
                tools.Commits.ToArray()),
            Inputs.Of(("reply", agent)));
        flow.Output(report);
        return flow;
    }

    /// <summary>Runs the CLI scenarios.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("""
                Reactifact.RepoAgent — coding agent behind an approval gate

                Usage:
                  dotnet run --project examples/Reactifact.RepoAgent -- [--deny] [--json]
                """).ConfigureAwait(false);
            return 0;
        }
        var deny = args.Contains("--deny", StringComparer.OrdinalIgnoreCase);
        var json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        var safeProvider = new FakeLLMProvider();
        safeProvider.Enqueue(LLMResponse.WithToolCalls([new LLMToolCall("c1", "run_tests", "{}")], model: "fake"));
        safeProvider.Enqueue(LLMResponse.Text("Tests pass (5).", "fake"));
        var safeTools = new RepoTools();
        var safeApp = BuildFlow(safeProvider, safeTools).BuildApplication();
        var safeResult = await safeApp.RunAsync(new Ticket("run the tests")).ConfigureAwait(false);
        var safeReport = safeResult.Require<ChangeReport>().Data;

        var commitProvider = new FakeLLMProvider();
        commitProvider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c2", "git_commit", "{\"message\":\"fix add()\"}")], model: "fake"));
        commitProvider.Enqueue(LLMResponse.Text(deny ? "Commit cancelled by human." : "Committed the fix.", "fake"));
        var commitTools = new RepoTools();
        var commitApp = BuildFlow(commitProvider, commitTools).BuildApplication();
        var first = await commitApp.RunAsync(new Ticket("fix the calculator and commit it")).ConfigureAwait(false);
        var pending = AssertPending(first.Context);
        var before = commitTools.Commits.ToArray();
        first.Context.ResolveQuestion(pending.Id, new ToolApprovalAnswer(!deny, deny ? "no" : "yes"));
        var second = await commitApp.RunAsync(first.Context).ConfigureAwait(false);
        var report = second.Context.Latest<ChangeReport>()?.Data;
        if (json)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(new
            {
                safe = safeReport,
                pending_question = pending.Data.Question,
                commits_before = before,
                commits_after = commitTools.Commits.ToArray(),
                report,
                denied = deny,
            }, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true })).ConfigureAwait(false);
            return 0;
        }
        await output.WriteLineAsync(">>> safe tool: the agent runs the tests with no approval needed").ConfigureAwait(false);
        await output.WriteLineAsync($"report: {safeReport.Summary}  commits=[{string.Join(", ", safeReport.Commits)}]").ConfigureAwait(false);
        await output.WriteLineAsync().ConfigureAwait(false);
        await output.WriteLineAsync(">>> destructive tool: the commit is gated behind approval").ConfigureAwait(false);
        await output.WriteLineAsync($"pending approval: '{pending.Data.Question}'").ConfigureAwait(false);
        await output.WriteLineAsync($"commits so far: [{string.Join(", ", before)}]  (nothing ran yet)").ConfigureAwait(false);
        await output.WriteLineAsync(deny
            ? "after denial — commits: [] (the destructive action never ran)"
            : $"after approval — commits: [{string.Join(", ", commitTools.Commits)}]").ConfigureAwait(false);
        await output.WriteLineAsync($"report: {report?.Summary ?? "(none)"}").ConfigureAwait(false);
        if (!deny)
        {
            await output.WriteLineAsync().ConfigureAwait(false);
            await output.WriteLineAsync("[confirmed] the destructive action ran only after a human said yes.").ConfigureAwait(false);
        }
        return 0;
    }

    private static PendingQuestionArtifact AssertPending(Context context)
    {
        var pending = context.LatestPendingQuestion()
                      ?? throw new InvalidOperationException("expected a pending approval question");
        return new PendingQuestionArtifact(pending);
    }

    private sealed record PendingQuestionArtifact(Artifact<PendingQuestion> Artifact)
    {
        public string Id => Artifact.Id;
        public PendingQuestion Data => Artifact.Data;
    }

    private static string FindRepoRoot()
    {
        foreach (var root in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var direct = Path.Combine(root, "sample_repo");
            if (Directory.Exists(direct))
            {
                return direct;
            }
            var example = Path.Combine(root, "examples", "Reactifact.RepoAgent", "sample_repo");
            if (Directory.Exists(example))
            {
                return example;
            }
        }
        throw new DirectoryNotFoundException("sample_repo not found");
    }
}
