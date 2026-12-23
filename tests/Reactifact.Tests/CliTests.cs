using System.Text.Json;
using Microsoft.Data.Sqlite;
using Reactifact;
using Reactifact.Cli;
using Reactifact.Demo;
using Reactifact.Sqlite;

namespace Reactifact.Tests;

public class CliTests
{
    public sealed record CliSeed(string Text);

    public sealed record CliAnswer(string Text);

    public static class ThrowingApp
    {
        public static Application BuildApp()
        {
            var flow = new Flow("throwing");
            var seed = flow.Input<CliSeed>();
            var answer = flow.Node<CliAnswer>(
                "boom",
                (Func<NodeContext, NodeOutput<CliAnswer>>)(ctx =>
                    throw new InvalidOperationException("boom from node")),
                Inputs.Of(("seed", seed)));
            flow.Output(answer);
            return flow.BuildApplication();
        }
    }

    public static class SampleApp
    {
        public static Application BuildApp()
        {
            var flow = new Flow("cli-sample");
            var seed = flow.Input<CliSeed>();
            var answer = flow.Node<CliAnswer>(
                "answer",
                ctx => new CliAnswer("got:" + ctx.Value<CliSeed>(seed).Text),
                Inputs.Of(("seed", seed)));
            flow.Output(answer);
            return flow.BuildApplication(new RunConfig { Budget = new Budget { MaxRuns = 5 } });
        }
    }

    private static string TestsAssembly => typeof(CliTests).Assembly.Location;

    private static string SampleType => typeof(SampleApp).FullName!;

    private static string SampleSeed => JsonSerializer.Serialize(new CliSeed("hello"));

    private static string DemoAssembly => typeof(DemoPipeline).Assembly.Location;

    private static string DemoType => typeof(DemoPipeline).FullName!;

    private static string DemoSeed => JsonSerializer.Serialize(new Question(DemoPipeline.QuestionText));

    private static async Task<(int Code, string Output, string Error)> RunAsync(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await CliApp.RunAsync(args, output, error);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task Run_Json_Executes_Flow_From_Assembly_And_Prints_Result()
    {
        var (code, output, error) = await RunAsync(
            "run", "--assembly", TestsAssembly, "--type", SampleType, "--seed", SampleSeed, "--json", "--trace");

        Assert.Equal(0, code);
        Assert.Equal("", error);
        using var document = JsonDocument.Parse(output);
        var root = document.RootElement;
        Assert.Equal("cli-sample", root.GetProperty("flow").GetString());
        Assert.Equal("completed", root.GetProperty("outcome").GetString());
        Assert.Equal(1, root.GetProperty("runs").GetInt32());
        Assert.Equal(0, root.GetProperty("errors").GetInt32());
        Assert.Equal(64, root.GetProperty("hash").GetString()!.Length);
        var answer = root.GetProperty("artifacts").EnumerateArray()
            .Single(artifact => artifact.GetProperty("type").GetString()!.EndsWith("CliAnswer", StringComparison.Ordinal));
        Assert.Equal("got:hello", answer.GetProperty("data").GetProperty("text").GetString());
        Assert.Equal(1, root.GetProperty("relations").GetArrayLength());
        Assert.Equal(1, root.GetProperty("trace").GetProperty("spans").GetArrayLength());
    }

    [Fact]
    public async Task Run_Human_Output_Shows_Artifacts_Relations_And_Trace()
    {
        var (code, output, _) = await RunAsync(
            "run", "--assembly", TestsAssembly, "--type", SampleType, "--member", "BuildApp",
            "--seed", SampleSeed, "--trace");

        Assert.Equal(0, code);
        Assert.Contains("flow: cli-sample", output);
        Assert.Contains("outcome: Completed", output);
        Assert.Contains("got:hello", output);
        Assert.Contains("relations:", output);
        Assert.Contains("trace: 1 spans", output);
        Assert.Contains("answer", output);
    }

    [Fact]
    public async Task Run_Supports_Context_File_Seed_File_And_Standard_Input()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-cli-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            // Multi-input demo flow is run from a prepared context file.
            var contextPath = Path.Combine(directory, "context.json");
            ContextSerializer.SaveFile(DemoPipeline.Seed(), contextPath);
            var (contextCode, contextOutput, contextError) = await RunAsync(
                "run", "--assembly", DemoAssembly, "--type", DemoType, "--member", "BuildApp",
                "--context", contextPath, "--json");
            Assert.Equal(0, contextCode);
            Assert.Equal("", contextError);
            using var contextDocument = JsonDocument.Parse(contextOutput);
            Assert.Equal("demo", contextDocument.RootElement.GetProperty("flow").GetString());
            Assert.Equal("completed", contextDocument.RootElement.GetProperty("outcome").GetString());
            Assert.Equal(3, contextDocument.RootElement.GetProperty("runs").GetInt32());
            var answer = contextDocument.RootElement.GetProperty("artifacts").EnumerateArray()
                .Single(artifact => artifact.GetProperty("type").GetString()!.EndsWith("Answer", StringComparison.Ordinal));
            Assert.Contains("$45,000", answer.GetProperty("data").GetProperty("text").GetString());

            var seedPath = Path.Combine(directory, "seed.json");
            await File.WriteAllTextAsync(seedPath, SampleSeed);
            var (seedCode, seedOutput, _) = await RunAsync(
                "run", "--assembly", TestsAssembly, "--type", SampleType, "--member", "BuildApp",
                "--seed-file", seedPath, "--json");
            Assert.Equal(0, seedCode);
            Assert.Contains("got:hello", seedOutput);

            using var output = new StringWriter();
            using var error = new StringWriter();
            var stdinCode = await CliApp.RunAsync(
                ["run", "--assembly", TestsAssembly, "--type", SampleType, "--seed", "-", "--json"],
                output,
                error,
                new StringReader(SampleSeed));
            Assert.Equal(0, stdinCode);
            Assert.Equal("", error.ToString());
            Assert.Contains("got:hello", output.ToString());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Run_Returns_NonCompleted_Exit_Code_When_Budget_Stops_The_Run()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-cli-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var contextPath = Path.Combine(directory, "context.json");
            ContextSerializer.SaveFile(DemoPipeline.Seed(), contextPath);
            var (code, output, error) = await RunAsync(
                "run", "--assembly", DemoAssembly, "--type", DemoType, "--member", "BuildApp",
                "--context", contextPath, "--max-runs", "1", "--json");

            Assert.Equal(3, code);
            Assert.Equal("", error);
            using var document = JsonDocument.Parse(output);
            Assert.Equal("budgetRunsExceeded", document.RootElement.GetProperty("outcome").GetString());
            Assert.Equal(1, document.RootElement.GetProperty("runs").GetInt32());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Run_Reports_Usage_Input_And_Runtime_Errors()
    {
        var missing = await RunAsync("run", "--type", SampleType);
        Assert.Equal(2, missing.Code);
        Assert.Contains("--assembly and --type are required", missing.Error);

        var badJson = await RunAsync("run", "--assembly", TestsAssembly, "--type", SampleType, "--seed", "{oops");
        Assert.Equal(2, badJson.Code);
        Assert.Contains("invalid seed JSON", badJson.Error);

        var missingAssembly = await RunAsync("run", "--assembly", "/no/such/assembly.dll", "--type", SampleType, "--seed", SampleSeed);
        Assert.Equal(2, missingAssembly.Code);
        Assert.Contains("assembly not found", missingAssembly.Error);

        var unknownCommand = await RunAsync("nope");
        Assert.Equal(2, unknownCommand.Code);
        Assert.Contains("unknown command", unknownCommand.Error);

        var runtime = await RunAsync(
            "run", "--assembly", TestsAssembly, "--type", typeof(ThrowingApp).FullName!,
            "--seed", SampleSeed, "--json");
        Assert.Equal(1, runtime.Code);
        Assert.Contains("boom from node", runtime.Error);
        Assert.Equal("", runtime.Output);
    }

    [Fact]
    public async Task Contracts_Command_Prints_Wiring_Mermaid_And_Describe()
    {
        var (jsonCode, jsonOutput, _) = await RunAsync(
            "contracts", "--assembly", DemoAssembly, "--type", DemoType, "--member", "BuildFlow");
        Assert.Equal(0, jsonCode);
        using (var document = JsonDocument.Parse(jsonOutput))
        {
            Assert.Equal("demo", document.RootElement.GetProperty("flow").GetString());
            Assert.Equal(3, document.RootElement.GetProperty("nodes").GetArrayLength());
        }

        var (mermaidCode, mermaidOutput, _) = await RunAsync(
            "contracts", "--assembly", DemoAssembly, "--type", DemoType, "--member", "BuildFlow", "--mermaid");
        Assert.Equal(0, mermaidCode);
        Assert.Contains("flowchart LR", mermaidOutput);
        Assert.Contains("node_answer", mermaidOutput);

        var (describeCode, describeOutput, _) = await RunAsync(
            "contracts", "--assembly", DemoAssembly, "--type", DemoType, "--member", "BuildFlow", "--describe");
        Assert.Equal(0, describeCode);
        Assert.Contains("Flow 'demo'", describeOutput);
    }

    [Fact]
    public async Task Traces_Command_Reads_Sqlite_TraceStore()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-cli-traces", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var database = Path.Combine(directory, "traces.db");
        try
        {
            var run = await DemoPipeline.RunAsync();
            var trace = run.Trace!;
            new SqliteTraceStore(database).Save(trace);

            var (latestCode, latestOutput, _) = await RunAsync("traces", "--db", database, "--latest");
            Assert.Equal(0, latestCode);
            using (var latest = JsonDocument.Parse(latestOutput))
            {
                Assert.Equal(trace.Id, latest.RootElement.GetProperty("id").GetString());
            }

            var (byIdCode, byIdOutput, _) = await RunAsync("traces", "--db", database, "--id", trace.Id);
            Assert.Equal(0, byIdCode);
            using (var byId = JsonDocument.Parse(byIdOutput))
            {
                Assert.Equal("demo", byId.RootElement.GetProperty("flow").GetString());
            }

            var (listCode, listOutput, _) = await RunAsync("traces", "--db", database);
            Assert.Equal(0, listCode);
            using (var list = JsonDocument.Parse(listOutput))
            {
                Assert.Equal(1, list.RootElement.GetArrayLength());
            }

            var notFound = await RunAsync("traces", "--db", database, "--id", "missing");
            Assert.Equal(1, notFound.Code);
            Assert.Contains("trace not found", notFound.Error);

            var missingDb = await RunAsync("traces", "--latest");
            Assert.Equal(2, missingDb.Code);
            Assert.Contains("--db is required", missingDb.Error);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Help_And_Version_Commands_Work()
    {
        var (helpCode, helpOutput, _) = await RunAsync("help");
        Assert.Equal(0, helpCode);
        Assert.Contains("Usage:", helpOutput);
        Assert.Contains("reactifact run", helpOutput);

        var (versionCode, versionOutput, _) = await RunAsync("version");
        Assert.Equal(0, versionCode);
        Assert.False(string.IsNullOrWhiteSpace(versionOutput));

        var (emptyCode, emptyOutput, _) = await RunAsync();
        Assert.Equal(2, emptyCode);
        Assert.Contains("Usage:", emptyOutput);
    }

    [Fact]
    public async Task Scenario_Command_Exports_Trace_To_Scenario_File()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-cli-scenario", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var database = Path.Combine(directory, "traces.db");
        var outputPath = Path.Combine(directory, "scenario.json");
        try
        {
            var run = await DemoPipeline.RunAsync();
            var trace = run.Trace!;
            new SqliteTraceStore(database).Save(trace);

            var (code, output, error) = await RunAsync(
                "scenario", "--db", database, "--run-id", trace.Id, "--output", outputPath);

            Assert.Equal(0, code);
            Assert.Equal("", error);
            Assert.Contains("scenario.json", output);
            var scenario = TraceScenario.Load(outputPath);
            Assert.Equal(trace.Id, scenario.TraceId);
            Assert.Equal("completed", scenario.Outcome);
            Assert.Equal(trace.Spans.Select(span => span.Node).Distinct().OrderBy(name => name).ToArray(),
                scenario.Agents);

            var (stdoutCode, stdout, _) = await RunAsync("scenario", "--db", database);
            Assert.Equal(0, stdoutCode);
            using var document = JsonDocument.Parse(stdout);
            Assert.Equal(trace.Id, document.RootElement.GetProperty("trace_id").GetString());
            Assert.True(document.RootElement.GetProperty("seeds").GetArrayLength() >= 1);

            var (missingCode, _, missingError) = await RunAsync("scenario", "--db", database, "--run-id", "missing");
            Assert.Equal(1, missingCode);
            Assert.Contains("trace not found", missingError);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
