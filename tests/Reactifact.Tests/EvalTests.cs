using System.Text.Json;
using Reactifact;

namespace Reactifact.Tests;

public class EvalTests
{
    private sealed record Prompt(string Text);
    private sealed record Draft(string Text);

    private static Application BuildUppercaseApp()
    {
        var flow = new Flow("uppercase");
        var prompt = flow.Input<Prompt>();
        var draft = flow.Node<Draft>(
            "draft",
            ctx => new Draft(ctx.Value<Prompt>(prompt).Text.ToUpperInvariant()),
            Inputs.Of(("prompt", prompt)));
        flow.Output(draft);
        return flow.BuildApplication();
    }

    private static EvalDataset<string, string> BuildDataset() => new("uppercase",
    [
        new EvalCase<string, string>("ok1", "hi", "HI"),
        new EvalCase<string, string>("bad", "bye", "WRONG"),
        new EvalCase<string, string>("ok2", "x", "X"),
    ]);

    [Fact]
    public void Exact_Text_Numeric_And_Contains_Metrics_Respect_Rules_And_Thresholds()
    {
        var exact = Metrics.Exact(42, 42);
        Assert.Equal("exact_match", exact.Name);
        Assert.Equal(1, exact.Score);
        Assert.True(exact.Passed);
        Assert.Null(exact.Detail);
        var mismatch = Metrics.Exact("a", "b");
        Assert.False(mismatch.Passed);
        Assert.Contains("expected 'b', got 'a'", mismatch.Detail);

        Assert.True(Metrics.Text("  hello \n\t world  ", "hello world").Passed);
        Assert.False(Metrics.Text("  hello   world", "hello world", normalizeWhitespace: false).Passed);
        Assert.False(Metrics.Text("Hello", "hello").Passed);
        Assert.False(Metrics.Text("a", "b").Passed);

        Assert.True(Metrics.Numeric(10.05, 10.0, tolerance: 0.1).Passed);
        var numericMismatch = Metrics.Numeric(10.2, 10.0, tolerance: 0.1);
        Assert.False(numericMismatch.Passed);
        Assert.Contains("difference", numericMismatch.Detail);
        Assert.Throws<ArgumentOutOfRangeException>(() => Metrics.Numeric(1, 1, tolerance: -1));

        Assert.True(Metrics.Contains("hello world", "world").Passed);
        Assert.False(Metrics.Contains("hello world", "WORLD").Passed);
        Assert.True(Metrics.Contains("hello world", "WORLD", StringComparison.OrdinalIgnoreCase).Passed);
    }

    [Fact]
    public void Json_Metric_Ignores_Key_Order_And_Number_Formatting_And_Reports_Differences()
    {
        var equal = Metrics.Json("{\"b\":2,\"a\":1.0}", "{\"a\":1,\"b\":2}");
        Assert.True(equal.Passed);
        Assert.Equal(1, equal.Score);
        Assert.Null(equal.Detail);

        Assert.False(Metrics.Json("{\"flag\":true}", "{\"flag\":false}").Passed);
        Assert.False(Metrics.Json("[1,2]", "[2,1]").Passed);

        var actual = "{\"user\":{\"name\":\"Alice\",\"tags\":[\"a\",\"b\"]},\"extra\":1}";
        var expected = "{\"user\":{\"name\":\"Bob\",\"tags\":[\"a\"]}}";
        var differences = Metrics.JsonDiff(actual, expected);
        Assert.Contains(differences, difference =>
            difference.Path == "$.extra" && difference.Kind == "unexpected" && difference.Actual == "1");
        Assert.Contains(differences, difference =>
            difference.Path == "$.user.name" && difference.Kind == "changed" &&
            difference.Expected == "\"Bob\"" && difference.Actual == "\"Alice\"");
        Assert.Contains(differences, difference =>
            difference.Path == "$.user.tags[1]" && difference.Kind == "unexpected");

        var nested = Metrics.JsonDiff("[{\"a\":1}]", "[{\"a\":2},3]");
        Assert.Contains(nested, difference => difference.Path == "$[0].a" && difference.Kind == "changed");
        Assert.Contains(nested, difference => difference.Path == "$[1]" && difference.Kind == "missing");

        var metric = Metrics.Json(actual, expected);
        Assert.False(metric.Passed);
        Assert.Contains("differences, first at", metric.Detail);

        var invalid = Metrics.Json("{oops", "{}");
        Assert.False(invalid.Passed);
        Assert.StartsWith("invalid JSON", invalid.Detail);
        Assert.ThrowsAny<JsonException>(() => Metrics.JsonDiff("{oops", "{}"));
    }

    [Fact]
    public void CitationScore_Computes_Precision_Recall_F1_And_Details()
    {
        var score = Metrics.CitationScore(["a", "b", "c"], ["b", "c", "d"]);

        Assert.Equal(2.0 / 3.0, score.Precision, 10);
        Assert.Equal(2.0 / 3.0, score.Recall, 10);
        Assert.Equal(2.0 / 3.0, score.F1, 10);
        Assert.Equal(["d"], score.Missing.ToArray());
        Assert.Equal(["a"], score.Extra.ToArray());

        var duplicate = Metrics.CitationScore(["a", "a"], ["a"]);
        Assert.Equal(1, duplicate.Precision);
        Assert.Equal(1, duplicate.Recall);
        Assert.Equal(1, duplicate.F1);

        var empty = Metrics.CitationScore([], []);
        Assert.Equal(1, empty.Precision);
        Assert.Equal(1, empty.Recall);
        Assert.Equal(1, empty.F1);
        var missingAll = Metrics.CitationScore([], ["a"]);
        Assert.Equal(0, missingAll.Precision);
        Assert.Equal(0, missingAll.Recall);
        Assert.Equal(0, missingAll.F1);
        Assert.Equal(["a"], missingAll.Missing.ToArray());
        var extraOnly = Metrics.CitationScore(["a"], []);
        Assert.Equal(0, extraOnly.Precision);
        Assert.Equal(1, extraOnly.Recall);
        Assert.Equal(["a"], extraOnly.Extra.ToArray());

        Assert.True(Metrics.CitationScore(["A"], ["a"], ignoreCase: true).F1 == 1);
        Assert.True(Metrics.Citations(["a", "b", "c"], ["b", "c", "d"], threshold: 0.5).Passed);
        var strict = Metrics.Citations(["a", "b", "c"], ["b", "c", "d"]);
        Assert.False(strict.Passed);
        Assert.Contains("missing: [d]", strict.Detail);
        Assert.Contains("extra: [a]", strict.Detail);
    }

    [Fact]
    public async Task EvalRunner_Evaluates_Dataset_Cases_And_Aggregates_Report()
    {
        var runner = new EvalRunner(new ScenarioLab(BuildUppercaseApp()));
        var app = BuildUppercaseApp();
        var runner2 = new EvalRunner(new ScenarioLab(app));

        var report = await runner.RunAsync(
            BuildDataset(),
            (scenario, input) => scenario.Seed(new Prompt(input)),
            result => result.Context.Latest<Draft>()!.Data.Text,
            (actual, expected) => Metrics.Text(actual, expected));

        Assert.Equal("uppercase", report.Name);
        Assert.Equal(3, report.Total);
        Assert.Equal(2, report.Passed);
        Assert.Equal(1, report.Failed);
        Assert.Equal(2.0 / 3.0, report.PassRate, 10);
        Assert.Equal(2.0 / 3.0, report.MeanScore, 10);
        Assert.False(report.AllPassed);
        Assert.Equal(["ok1", "bad", "ok2"], report.Cases.Select(result => result.CaseId).ToArray());

        var ok = report.Cases[0];
        Assert.True(ok.Passed);
        Assert.Equal("text_match", ok.Metric!.Name);
        Assert.Equal(1, ok.Metric.Score);
        Assert.Null(ok.Error);
        Assert.NotNull(ok.Hash);
        Assert.NotNull(ok.Result);
        Assert.NotNull(ok.Result!.Trace);

        var bad = report.Cases[1];
        Assert.False(bad.Passed);
        Assert.Equal(0, bad.Metric!.Score);
        Assert.Contains("expected 'WRONG', got 'BYE'", bad.Metric.Detail);

        var exception = Assert.Throws<EvalFailedException>(() => report.EnsurePassed());
        Assert.Same(report, exception.Report);
        Assert.Contains("1/3 case(s) failed", exception.Message);

        var json = report.ToJson();
        using var document = JsonDocument.Parse(json);
        Assert.Equal("uppercase", document.RootElement.GetProperty("name").GetString());
        Assert.Equal(1, document.RootElement.GetProperty("failed").GetInt32());
        Assert.Equal(3, document.RootElement.GetProperty("cases").GetArrayLength());
        Assert.Equal(json, (await runner2.RunAsync(
            BuildDataset(),
            (scenario, input) => scenario.Seed(new Prompt(input)),
            result => result.Context.Latest<Draft>()!.Data.Text,
            (actual, expected) => Metrics.Text(actual, expected))).ToJson());
    }

    [Fact]
    public async Task EvalRunner_AllPassed_Report_Does_Not_Throw_And_Captures_Case_Errors()
    {
        var runner = new EvalRunner(new ScenarioLab(BuildUppercaseApp()));
        var dataset = new EvalDataset<string, string>("subset",
        [
            new EvalCase<string, string>("ok1", "hi", "HI"),
            new EvalCase<string, string>("ok2", "x", "X"),
        ]);

        var report = await runner.RunAsync(
            dataset,
            (scenario, input) => scenario.Seed(new Prompt(input)),
            result => result.Context.Latest<Draft>()!.Data.Text,
            (actual, expected) => Metrics.Text(actual, expected));

        Assert.True(report.AllPassed);
        Assert.Equal(1.0, report.PassRate);
        Assert.Equal(1.0, report.MeanScore);
        report.EnsurePassed();

        var failing = await runner.RunAsync(
            new EvalDataset<string, string>("broken", [new EvalCase<string, string>("case", "hi", "HI")]),
            (scenario, input) => scenario
                .Seed(new Prompt(input))
                .Expect<Draft>(draft => draft.Data.Text == "impossible", "intentional failure"),
            result => result.Context.Latest<Draft>()!.Data.Text,
            (actual, expected) => Metrics.Text(actual, expected));

        var failedCase = Assert.Single(failing.Cases);
        Assert.False(failedCase.Passed);
        Assert.Null(failedCase.Metric);
        Assert.Null(failedCase.Result);
        Assert.Null(failedCase.Hash);
        Assert.Contains("intentional failure", failedCase.Error);
        Assert.Throws<EvalFailedException>(() => failing.EnsurePassed());
    }

    [Fact]
    public void EvalDataset_Rejects_Duplicate_Case_Ids()
    {
        Assert.Throws<ArgumentException>(() => new EvalDataset<string, string>("dupes",
        [
            new EvalCase<string, string>("same", "a", "A"),
            new EvalCase<string, string>("same", "b", "B"),
        ]));
    }
}
