using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Reactifact.AI;
using Reactifact.Masking;

namespace Reactifact.MaskingExample;

/// <summary>
/// Sends an employee directory through a masking provider: names, emails and
/// phones leave as placeholders, the model analyzes the table, and real values
/// are restored before the answer is stored or printed.
/// </summary>
public static class MaskingExample
{
    private const string Table = """
        Name | Email | Phone | Salary | Department
        Ada Lovelace | ada@example.com | 555-0100 | 180000 | Engineering
        Grace Hopper | grace@example.com | 555-0101 | 170000 | Engineering
        Alan Turing | alan@example.com | 555-0102 | 165000 | Research
        """;

    private const string SystemPrompt =
        "You are a compensation analyst at Northwind. Answer strictly from the directory you are given; do not invent rows.";

    /// <summary>Typed report restored from the masked JSON answer.</summary>
    public sealed record EmployeeReport(
        string TopName,
        string TopEmail,
        int TopSalary,
        string TopDepartment,
        string[] Top3);

    /// <summary>Runs the masking demo (free text or <c>--json</c> typed report).</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("""
                Reactifact.Masking — mask a directory, analyze it, restore the answer

                Usage:
                  dotnet run --project examples/Reactifact.Masking [-- --json] [--live]
                """).ConfigureAwait(false);
            return 0;
        }
        var jsonMode = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        var live = args.Contains("--live", StringComparer.OrdinalIgnoreCase);
        ILLMProvider? inner = null;
        if (live)
        {
            DotEnv.Load();
            var spec = LLMSpec.DetectEnvironment();
            inner = spec?.Build(onError: failure =>
                Console.Error.WriteLine($"LLM unavailable: {failure.Reason}"));
            if (inner is null)
            {
                await error.WriteLineAsync("No provider configured: set OPENROUTER_API_KEY or OPENAI_* env vars, or run without --live.")
                    .ConfigureAwait(false);
                return 2;
            }
        }
        var standIn = inner is null ? new DirectoryStandIn(jsonMode) : null;
        var provider = inner ?? standIn!;
        var events = new List<MaskEvent>();
        var detectors = new IDetector[]
        {
            new RegexDetector(RegexDetector.DefaultPatterns.Append(("phone", @"\b555-\d{4}\b"))),
            new DictionaryDetector(new Dictionary<string, string>
            {
                ["Ada Lovelace"] = "EMP-010",
                ["Grace Hopper"] = "EMP-011",
                ["Alan Turing"] = "EMP-012",
            }, kind: "person"),
        };
        var codec = new PlaceholderCodec(new string('k', 32), scope: "masking-example");
        var masking = new MaskingLLM(
            provider,
            detectors,
            new MaskingPolicy(),
            codec,
            onEvent: item =>
            {
                lock (events)
                {
                    events.Add(item);
                }
            });
        var userPrompt = BuildUserPrompt(Table);
        var request = new LLMRequest
        {
            Messages = [LLMMessage.System(SystemPrompt), LLMMessage.User(userPrompt)],
            Temperature = 0.0,
            MaxOutputTokens = 1024,
        };
        string wire;
        string maskedAnswer;
        string restored;
        EmployeeReport? report = null;
        try
        {
            if (jsonMode)
            {
                report = await StructuredLLM.CompleteAsync<EmployeeReport>(masking, request).ConfigureAwait(false);
                maskedAnswer = standIn?.LastResponse ?? "(structured output restored by MaskingLLM)";
                restored = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
            }
            else
            {
                var response = await masking.CompleteAsync(request).ConfigureAwait(false);
                maskedAnswer = standIn?.LastResponse ?? response.Message.Content ?? "";
                restored = response.Message.Content ?? "";
            }
            wire = standIn?.LastUserContent ?? userPrompt;
        }
        catch (Exception ex)
        {
            await error.WriteLineAsync($"The run failed: {ex.Message}").ConfigureAwait(false);
            return 1;
        }
        await output.WriteLineAsync("=== what the vendor receives (masked) =========================").ConfigureAwait(false);
        await output.WriteLineAsync(wire).ConfigureAwait(false);
        await output.WriteLineAsync("\n=== what the model answers (placeholders) =====================").ConfigureAwait(false);
        await output.WriteLineAsync(maskedAnswer).ConfigureAwait(false);
        await output.WriteLineAsync("\n=== what the application stores (restored) ====================").ConfigureAwait(false);
        await output.WriteLineAsync(restored).ConfigureAwait(false);
        await output.WriteLineAsync("").ConfigureAwait(false);
        var counts = events.Count == 0
            ? new Dictionary<string, int>()
            : events[0].Counts.ToDictionary(pair => pair.Key, pair => pair.Value);
        await output.WriteLineAsync($"masked: {JsonSerializer.Serialize(counts)}").ConfigureAwait(false);
        await output.WriteLineAsync($"model: {(live ? provider.GetType().Name : "offline stand-in")}").ConfigureAwait(false);

        var problems = new List<string>();
        foreach (var secret in new[] { "Ada Lovelace", "Grace Hopper", "Alan Turing", "ada@example.com", "grace@example.com", "alan@example.com", "555-0100", "555-0101", "555-0102" })
        {
            if (wire.Contains(secret, StringComparison.Ordinal))
            {
                problems.Add($"sensitive value crossed the wire: {secret}");
            }
        }
        if (!wire.Contains("[[", StringComparison.Ordinal))
        {
            problems.Add("the wire request contained no placeholders");
        }
        if (!restored.Contains("Ada Lovelace", StringComparison.Ordinal) ||
            !restored.Contains("ada@example.com", StringComparison.Ordinal))
        {
            problems.Add("restored answer does not contain the original top employee values");
        }
        if (jsonMode && report is not null)
        {
            if (report.TopName != "Ada Lovelace" || report.TopEmail != "ada@example.com" ||
                report.TopSalary != 180000 || report.TopDepartment != "Engineering" || report.Top3.Length != 3)
            {
                problems.Add("typed report fields do not match the reference");
            }
        }
        foreach (var problem in problems)
        {
            await error.WriteLineAsync($"FAIL: {problem}").ConfigureAwait(false);
        }
        if (problems.Count > 0)
        {
            return 1;
        }
        await output.WriteLineAsync("OK: no identity or contact data crossed the wire.").ConfigureAwait(false);
        return 0;
    }

    private static string BuildUserPrompt(string table) => $"""
        Directory:
        {table}

        Question: who earns the highest salary, which department are they in, and who are the top 3 earners?
        """;

    private sealed partial class DirectoryStandIn : ILLMProvider
    {
        private readonly bool _jsonMode;

        public DirectoryStandIn(bool jsonMode) => _jsonMode = jsonMode;

        public string? LastUserContent { get; private set; }
        public string? LastResponse { get; private set; }

        public ValueTask<LLMResponse> CompleteAsync(LLMRequest request, CancellationToken cancellationToken = default)
        {
            var user = request.Messages.LastOrDefault(message => message.Role == LLMRole.User)?.Content ?? "";
            LastUserContent = user;
            var rows = ParseRows(user);
            var ordered = rows.OrderByDescending(row => row.Salary).ToArray();
            string response;
            if (_jsonMode)
            {
                var top = ordered[0];
                response = JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["topName"] = top.Name,
                    ["topEmail"] = top.Email,
                    ["topSalary"] = top.Salary,
                    ["topDepartment"] = top.Department,
                    ["top3"] = ordered.Take(3).Select(row => row.Name).ToArray(),
                });
            }
            else
            {
                var top = ordered[0];
                response = $"Highest paid: {top.Name} <{top.Email}> earning ${top.Salary} in {top.Department}. " +
                           $"Top 3: {string.Join(", ", ordered.Take(3).Select(row => row.Name))}.";
            }
            LastResponse = response;
            return ValueTask.FromResult(LLMResponse.Text(response, "offline stand-in"));
        }

        public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
            LLMRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await CompleteAsync(request, cancellationToken).ConfigureAwait(false);
            yield return new LLMStreamEvent(Text: response.Message.Content, Completed: true);
        }

        private static List<Row> ParseRows(string user)
        {
            var rows = new List<Row>();
            foreach (var line in user.Split('\n'))
            {
                var parts = line.Split('|').Select(part => part.Trim()).ToArray();
                if (parts.Length < 5 || !int.TryParse(parts[3], out var salary))
                {
                    continue;
                }
                rows.Add(new Row(parts[0], parts[1], salary, parts[4]));
            }
            return rows;
        }

        private sealed record Row(string Name, string Email, int Salary, string Department);
    }
}
