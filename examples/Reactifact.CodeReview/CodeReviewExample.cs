using System.Text.Json;
using System.Text.RegularExpressions;
using Reactifact.AI;

namespace Reactifact.CodeReviewExample;

/// <summary>
/// Code-review agent: a unified diff becomes ChangedFile artifacts, each file
/// gets deterministic rules plus optional LLM findings, and a final report
/// links the reviewed files through provenance.
/// </summary>
public static partial class CodeReviewExample
{
    /// <summary>Demo diff containing print, eval and TODO added lines.</summary>
    public const string DemoDiff = """
        diff --git a/app.py b/app.py
        --- a/app.py
        +++ b/app.py
        @@ -1,4 +1,7 @@
         def run(user_input):
        +    print("debug", user_input)
        +    eval(user_input)
        +    # TODO: validate the input
             return user_input
        """;

    private const string ReviewSystem =
        "You are a careful code reviewer. Review only the added lines in the provided unified diff. " +
        "Report concrete, actionable findings; do not invent issues. Prefer severity=error for security/data-loss bugs, " +
        "warning for likely defects, info for maintainability notes.";

    private static readonly (Regex Pattern, string Severity, string Rule, string Message)[] Rules =
    [
        (new Regex(@"\b(?:eval|exec)\s*\(", RegexOptions.CultureInvariant), "error", "dynamic-code",
            "Avoid eval/exec on untrusted input."),
        (new Regex(@"\bshell\s*=\s*True\b", RegexOptions.CultureInvariant), "error", "shell-true",
            "Avoid shell=True; pass an argument list."),
        (new Regex(@"(?i)\b(?:password|secret|token)\s*=\s*['""][^'""]+", RegexOptions.CultureInvariant), "error",
            "hardcoded-secret", "Do not hardcode credentials; read them from configuration/secrets."),
        (new Regex(@"\bexcept\s*:", RegexOptions.CultureInvariant), "warning", "bare-except",
            "Catch a specific exception instead of a bare except."),
        (new Regex(@"\b(?:TODO|FIXME)\b", RegexOptions.CultureInvariant), "info", "todo",
            "Resolve the TODO/FIXME or link it to a tracked issue."),
        (new Regex(@"\bprint\s*\(", RegexOptions.CultureInvariant), "info", "debug-print",
            "Prefer structured logging over print in library code."),
    ];

    /// <summary>Runs the review CLI: <c>--demo</c>, <c>--diff &lt;file&gt;</c>, stdin or <c>--json</c>.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("""
                Reactifact.CodeReview — review a unified diff

                Usage:
                  dotnet run --project examples/Reactifact.CodeReview -- [--demo] [--diff <file>|-]
                      [--instructions <text>] [--json] [--llm]

                Without --demo/--diff reads a diff from standard input.
                """).ConfigureAwait(false);
            return 0;
        }
        var json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        var demo = args.Contains("--demo", StringComparer.OrdinalIgnoreCase);
        var instructions = ValueOf(args, "--instructions") ?? "";
        var diffPath = ValueOf(args, "--diff");
        string diff;
        if (demo)
        {
            diff = DemoDiff;
        }
        else if (diffPath is null or "-")
        {
            diff = await Console.In.ReadToEndAsync().ConfigureAwait(false);
        }
        else
        {
            if (!File.Exists(diffPath))
            {
                await error.WriteLineAsync($"diff file not found: {diffPath}").ConfigureAwait(false);
                return 2;
            }
            diff = await File.ReadAllTextAsync(diffPath).ConfigureAwait(false);
        }
        if (string.IsNullOrWhiteSpace(diff))
        {
            await error.WriteLineAsync("No review report was produced: empty diff.").ConfigureAwait(false);
            return 1;
        }
        ILLMProvider? llm = null;
        if (args.Contains("--llm", StringComparer.OrdinalIgnoreCase))
        {
            DotEnv.Load();
            var spec = LLMSpec.DetectEnvironment();
            llm = spec?.Build(onError: failure => Console.Error.WriteLine($"LLM unavailable: {failure.Reason}"));
            if (llm is null)
            {
                await error.WriteLineAsync("No provider configured for --llm; set OPENROUTER_API_KEY/OPENAI_*.").ConfigureAwait(false);
                return 2;
            }
        }
        var resources = new RuntimeResources();
        if (llm is not null)
        {
            resources.Register<ILLMProvider>(llm);
        }
        var app = BuildFlow().BuildApplication(new RunConfig { Resources = resources });
        var result = await app.RunAsync(new ReviewRequest(diff, instructions)).ConfigureAwait(false);
        var report = result.Latest<ReviewReport>()?.Data;
        if (report is null)
        {
            await error.WriteLineAsync("No review report was produced.").ConfigureAwait(false);
            return 1;
        }
        if (json)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true }))
                .ConfigureAwait(false);
        }
        else
        {
            await output.WriteLineAsync(report.Text).ConfigureAwait(false);
        }
        return 0;
    }

    /// <summary>Builds the parse → per-file review → report flow.</summary>
    public static Flow BuildFlow()
    {
        var flow = new Flow("code-review");
        var request = flow.Input<ReviewRequest>();
        var parsed = flow.Node<ChangedFile>(
            "parse_diff",
            ctx =>
            {
                var reviewRequest = ctx.Get<ReviewRequest>("request");
                var index = 0;
                foreach (var (path, patch) in SplitDiff(reviewRequest.Data.Diff))
                {
                    ctx.Changes.Create(new ChangedFile(reviewRequest.Id, path, patch),
                        $"file:{reviewRequest.Id}:{index++}");
                }
                return NodeOutput<ChangedFile>.None;
            },
            Inputs.Of(("request", request)));
        var review = flow.Node<FileReview>(
            "review_file",
            async ctx =>
            {
                var file = ctx.Get<ChangedFile>("file");
                var requestArtifact = ctx.Get<ReviewRequest>("request");
                var findings = DeterministicFindings(file.Data.Path, file.Data.Patch).ToList();
                if (ctx.Resources.TryGet<ILLMProvider>() is { } llm)
                {
                    try
                    {
                        var body = await StructuredLLM.CompleteAsync<ReviewBody>(
                            llm,
                            new LLMRequest
                            {
                                SystemPrompt = ReviewSystem,
                                Messages =
                                [
                                    LLMMessage.User(
                                        $"File: {file.Data.Path}\n\n{file.Data.Patch}\n\n" +
                                        $"Instructions: {(string.IsNullOrWhiteSpace(requestArtifact.Data.Instructions) ? "(none)" : requestArtifact.Data.Instructions)}"),
                                ],
                            },
                            cancellationToken: ctx.CancellationToken).ConfigureAwait(false);
                        findings.AddRange(body.Findings.Select(item => item with
                        {
                            File = file.Data.Path,
                            Rule = string.IsNullOrWhiteSpace(item.Rule) ? "llm" : item.Rule,
                            Severity = string.IsNullOrWhiteSpace(item.Severity) ? "warning" : item.Severity.ToLowerInvariant(),
                        }));
                    }
                    catch (Exception ex) when (ex is LLMStructuredOutputException or LLMProviderException or HttpRequestException or InvalidOperationException)
                    {
                        // Deterministic findings remain authoritative when optional LLM review fails.
                    }
                }
                var deduped = Deduplicate(findings);
                return NodeOutput.Create(
                    new FileReview(file.Data.RequestId, file.Data.Path, deduped),
                    $"review:{file.Id}",
                    new ProvenanceLink(Relations.DerivedFrom, file.Id));
            },
            Inputs.Of(("file", parsed.Created), ("request", request.Readonly())));
        var allReviews = review.Created.Many().Readonly();
        var report = flow.Node<ReviewReport>(
            "build_report",
            ctx =>
            {
                var current = ctx.Get<FileReview>("review");
                var reviews = ctx.GetAll<FileReview>("reviews")
                    .Where(item => item.Data.RequestId == current.Data.RequestId)
                    .OrderBy(item => item.Data.Path, StringComparer.Ordinal)
                    .ThenBy(item => item.Id, StringComparer.Ordinal)
                    .ToArray();
                if (reviews.Length == 0)
                {
                    reviews = [current];
                }
                var rendered = RenderReport(current.Data.RequestId, reviews.Select(item => item.Data).ToArray());
                var links = reviews.Select(item => new ProvenanceLink("reviewed", item.Id)).ToArray();
                return NodeOutput.Create(rendered, $"review-report:{current.Data.RequestId}", links);
            },
            Inputs.Of(("review", review.Created), ("reviews", allReviews)));
        flow.Output(report);
        return flow;
    }

    /// <summary>Splits a unified diff into (path, patch) blocks.</summary>
    public static IReadOnlyList<(string Path, string Patch)> SplitDiff(string diff)
    {
        var blocks = new List<(string Path, string Patch)>();
        string? path = null;
        var lines = new List<string>();
        void Flush()
        {
            if (path is not null && lines.Count > 0)
            {
                blocks.Add((path, string.Join("\n", lines)));
            }
        }
        foreach (var line in diff.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var header = GitHeaderRegex().Match(line);
            if (header.Success)
            {
                Flush();
                path = header.Groups[2].Value.Trim();
                lines = [line];
                continue;
            }
            if (path is null && line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                var candidate = line[4..].Trim();
                path = candidate.StartsWith("b/", StringComparison.Ordinal) ? candidate[2..] : candidate;
                lines = [line];
                continue;
            }
            if (path is not null)
            {
                lines.Add(line);
            }
        }
        Flush();
        if (blocks.Count == 0)
        {
            blocks.Add(("(input)", diff));
        }
        return blocks;
    }

    /// <summary>Yields (new file line number, text) for added lines in a patch.</summary>
    public static IEnumerable<(int Line, string Text)> AddedLines(string patch)
    {
        var newLine = 0;
        foreach (var line in patch.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var hunk = HunkRegex().Match(line);
            if (hunk.Success)
            {
                newLine = int.Parse(hunk.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                continue;
            }
            if (line.StartsWith("+++", StringComparison.Ordinal) || line.StartsWith("---", StringComparison.Ordinal) ||
                line.StartsWith("diff --git", StringComparison.Ordinal))
            {
                continue;
            }
            if (line.StartsWith('+'))
            {
                yield return (newLine, line[1..]);
                newLine++;
            }
            else if (line.StartsWith(' '))
            {
                newLine++;
            }
        }
    }

    /// <summary>Applies deterministic rules to added lines.</summary>
    public static IReadOnlyList<Finding> DeterministicFindings(string path, string patch)
    {
        var findings = new List<Finding>();
        foreach (var (line, text) in AddedLines(patch))
        {
            foreach (var (pattern, severity, rule, message) in Rules)
            {
                if (pattern.IsMatch(text))
                {
                    findings.Add(new Finding
                    {
                        File = path,
                        Line = line,
                        Severity = severity,
                        Rule = rule,
                        Message = message,
                    });
                }
            }
        }
        return findings;
    }

    /// <summary>Renders deterministic Markdown from file reviews.</summary>
    public static ReviewReport RenderReport(string requestId, IReadOnlyList<FileReview> reviews)
    {
        var findings = reviews.SelectMany(review => review.Findings)
            .OrderBy(finding => finding.File, StringComparer.Ordinal)
            .ThenBy(finding => finding.Line ?? 0)
            .ThenBy(finding => finding.Severity, StringComparer.Ordinal)
            .ThenBy(finding => finding.Message, StringComparer.Ordinal)
            .ToArray();
        var errors = findings.Count(item => item.Severity == "error");
        var warnings = findings.Count(item => item.Severity == "warning");
        var infos = findings.Count(item => item.Severity == "info");
        var lines = new List<string>
        {
            $"# Code review {requestId}",
            "",
            $"{reviews.Count} file(s), {findings.Length} finding(s): {errors} error, {warnings} warning, {infos} info.",
            "",
        };
        foreach (var finding in findings)
        {
            var location = finding.Line is { } number ? $"{finding.File}:{number}" : finding.File;
            lines.Add($"- **{finding.Severity}** `{location}` ({finding.Rule}): {finding.Message}");
        }
        if (findings.Length == 0)
        {
            lines.Add("No issues found in the added lines.");
        }
        return new ReviewReport(requestId, reviews.Count, findings.Length, string.Join("\n", lines));
    }

    private static IReadOnlyList<Finding> Deduplicate(IEnumerable<Finding> findings)
    {
        var seen = new HashSet<(int?, string, string)>();
        var result = new List<Finding>();
        foreach (var finding in findings)
        {
            if (seen.Add((finding.Line, finding.Rule, finding.Message)))
            {
                result.Add(finding);
            }
        }
        return result;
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

    [GeneratedRegex(@"^diff --git a/(.+) b/(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex GitHeaderRegex();

    [GeneratedRegex(@"^@@ -\d+(?:,\d+)? \+(\d+)(?:,\d+)? @@", RegexOptions.CultureInvariant)]
    private static partial Regex HunkRegex();
}
