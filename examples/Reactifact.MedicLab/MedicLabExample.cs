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
    /// <summary>Builds the hypothesis investigation flow.</summary>
    public static Flow BuildFlow()
    {
        var flow = new Flow("medic-lab");
        var question = flow.Input<Question>();
        var generator = flow.Node<Hypothesis>(
            "generator",
            MedicLabSteps.Generator,
            Inputs.Of(("question", question)),
            provenance: null);

        var investigator = flow.Node<Hypothesis>(
            "investigator",
            MedicLabSteps.Investigator,
            Inputs.Of(("hyp_art", flow.Watch<Hypothesis>().Where(hyp => hyp.Status == "open").Debounce())),
            provenance: null);
        _ = investigator;

        var reporter = flow.Node<ResearchReport>(
            "reporter",
            MedicLabSteps.Reporter,
            Inputs.Of(("question", question.Readonly()), ("hyp_art", flow.Watch<Hypothesis>().Where(hyp => hyp.Status != "open").Debounce())),
            provenance: null);

        flow.Output(reporter.Created);
        return flow;
    }

    /// <summary>Runs the deterministic CLI.</summary>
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
                """).ConfigureAwait(false);
            return 0;
        }
        var question = ValueOf(args, "--question") ?? "Does vitamin D prevent winter colds?";
        var json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        var result = await BuildFlow().BuildApplication().RunAsync(new Question(question)).ConfigureAwait(false);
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
