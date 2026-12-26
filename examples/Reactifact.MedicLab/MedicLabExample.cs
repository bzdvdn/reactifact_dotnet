using System.Globalization;
using System.Text.Json;

namespace Reactifact.MedicLabExample;

/// <summary>
/// Evidence-based hypothesis laboratory: a question spawns competing
/// hypotheses, each investigated over local fixture pages with deterministic
/// support/contradiction scoring, then ranked into an explicit uncertainty report.
/// </summary>
public static class MedicLabExample
{
    /// <summary>Builds the hypothesis investigation flow (optionally with HITL steering).</summary>
    public static Flow BuildFlow(bool interactive = false)
    {
        var flow = new Flow("medic-lab");
        var question = flow.Input<Question>();
        var generator = flow.Node<Hypothesis>(
            "generator",
            MedicLabSteps.Generator,
            Inputs.Of(("question", question)),
            provenance: null);
        _ = generator;

        var investigator = flow.Node<Hypothesis>(
            "investigator",
            MedicLabSteps.Investigator,
            Inputs.Of(("hyp_art", flow.Watch<Hypothesis>().Where(hyp => hyp.Status == "open").Debounce())),
            provenance: null);
        _ = investigator;

        if (interactive)
        {
            var terminal = flow.Watch<Hypothesis>().Where(hyp => hyp.Status != "open").Debounce();
            var steer = flow.Node<Hypothesis>(
                "steer",
                MedicLabSteps.Steer,
                Inputs.Of(("question", question.Readonly()), ("hyp_art", terminal)),
                provenance: null);
            _ = steer;

            var applySteer = flow.Node<Hypothesis>(
                "apply_steer",
                MedicLabSteps.ApplySteer,
                Inputs.Of(
                    ("answer", flow.Watch<SteerDecision>("steer")),
                    ("question", question.Readonly())),
                provenance: null);
            _ = applySteer;

            var reporter = flow.Node<ResearchReport>(
                "reporter",
                MedicLabSteps.ReporterInteractive,
                Inputs.Of(
                    ("signal", flow.Watch<ReportRequest>()),
                    ("question", question.Readonly())),
                provenance: null);
            flow.Output(reporter.Created);
        }
        else
        {
            var reporter = flow.Node<ResearchReport>(
                "reporter",
                MedicLabSteps.Reporter,
                Inputs.Of(
                    ("question", question.Readonly()),
                    ("hyp_art", flow.Watch<Hypothesis>().Where(hyp => hyp.Status != "open").Debounce())),
                provenance: null);
            flow.Output(reporter.Created);
        }
        return flow;
    }

    /// <summary>Builds the deterministic or interactive application.</summary>
    public static Application BuildApplication(bool interactive = false, ITraceStore? traceStore = null) =>
        BuildFlow(interactive).BuildApplication(new RunConfig
        {
            Traces = true,
            TraceStore = traceStore,
            Budget = new Budget { MaxRuns = 300 },
            MaxConcurrency = 2,
        });

    /// <summary>Runs the deterministic CLI, interactive chat or web host.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("""
                Reactifact.MedicLab — evidence-based hypothesis laboratory

                Usage:
                  dotnet run --project examples/Reactifact.MedicLab -- [--question <text>] [--json]
                  dotnet run --project examples/Reactifact.MedicLab -- chat
                  dotnet run --project examples/Reactifact.MedicLab -- web [--url=<url>]

                chat deepens hypotheses through human steering before reporting.
                web starts the ASP.NET Core host on :5087.
                """).ConfigureAwait(false);
            return 0;
        }
        if (args.Contains("web", StringComparer.OrdinalIgnoreCase) || args.Contains("--web", StringComparer.OrdinalIgnoreCase))
        {
            var url = args.FirstOrDefault(argument => argument.StartsWith("--url=", StringComparison.Ordinal))?[6..]
                      ?? "http://127.0.0.1:5087";
            await using var web = MedicLabServer.BuildWebApplication(url);
            await output.WriteLineAsync($"Reactifact medic-lab web: {url}").ConfigureAwait(false);
            await output.WriteLineAsync($"Chat: {url}/api/chat  Traces: {url}/traces").ConfigureAwait(false);
            await web.RunAsync().ConfigureAwait(false);
            return 0;
        }
        if (args.Contains("chat", StringComparer.OrdinalIgnoreCase))
        {
            var chat = MedicLabChat.BuildChat();
            await output.WriteLineAsync("medic-lab — evidence-based hypothesis laboratory.").ConfigureAwait(false);
            await output.WriteLineAsync("Ask a question; answer steering prompts with a hypothesis number or 'stop'.").ConfigureAwait(false);
            while (true)
            {
                await output.WriteAsync("You: ").ConfigureAwait(false);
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
                    await chat.DeleteSessionAsync(MedicLabChat.SessionId).ConfigureAwait(false);
                    await output.WriteLineAsync("New session.").ConfigureAwait(false);
                    continue;
                }
                var turn = await chat.InvokeAsync(text, MedicLabChat.SessionId).ConfigureAwait(false);
                if (turn.Waiting)
                {
                    await output.WriteLineAsync(turn.PendingQuestion ?? turn.Reply).ConfigureAwait(false);
                    continue;
                }
                await output.WriteLineAsync(turn.Reply).ConfigureAwait(false);
            }
            return 0;
        }
        var question = ValueOf(args, "--question") ?? "Does vitamin D prevent winter colds?";
        var json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        var result = await BuildApplication().RunAsync(new Question(question)).ConfigureAwait(false);
        var report = result.Context.Latest<ResearchReport>()?.Data;
        if (report is null)
        {
            await error.WriteLineAsync("No research report was produced.").ConfigureAwait(false);
            return 1;
        }
        if (json)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true }))
                .ConfigureAwait(false);
            return 0;
        }
        await output.WriteLineAsync($"question: {question}").ConfigureAwait(false);
        await output.WriteLineAsync($"answer: {report.Answer}").ConfigureAwait(false);
        await output.WriteLineAsync($"uncertainty: {report.Uncertainty}").ConfigureAwait(false);
        foreach (var rank in report.Ranking)
        {
            await output.WriteLineAsync(
                $"  - [{rank.Verdict}] {rank.Statement} (score {rank.Score.ToString("0.##", CultureInfo.InvariantCulture)}, {rank.Supports} for / {rank.Contradicts} against, coverage {rank.Coverage})")
                .ConfigureAwait(false);
        }
        return 0;
    }

    private static string? ValueOf(string[] args, string option)
    {
        for (var index = 0; index < args.Length; index++)
        {
            if (string.Equals(args[index], option, StringComparison.Ordinal))
            {
                return index + 1 < args.Length ? args[index + 1] : null;
            }
            if (args[index].StartsWith(option + "=", StringComparison.Ordinal))
            {
                return args[index][(option.Length + 1)..];
            }
        }
        return null;
    }
}
