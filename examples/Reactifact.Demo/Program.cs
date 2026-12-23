using System.Globalization;
using Reactifact;
using Reactifact.Demo;

// reactifact demo — one auditable answer, computed and cited, no API key.
// A C# port of reactifact/demo.py from the Python framework.

var first = await DemoPipeline.RunAsync();
var second = await DemoPipeline.RunAsync();

var answer = first.Require<Answer>();
var spend = first.Require<Spend>();
var variance = first.Require<Variance>();

string Percent(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);
string Money(double value) => "$" + value.ToString("N0", CultureInfo.InvariantCulture);

Console.WriteLine();
Console.WriteLine("reactifact demo — computed, cited, reproducible");
Console.WriteLine();
Console.WriteLine($"question {DemoPipeline.QuestionText}");
Console.WriteLine($"sources  {string.Join(" · ", first.Context.Sources(answer))}");
Console.WriteLine();
Console.WriteLine($"answer   {answer.Data.Text}");
Console.WriteLine();
Console.WriteLine(
    $"computed cloud spend {Money(spend.Data.Total)} " +
    $"({string.Join(", ", spend.Data.ByMonth.Select(m => $"{m.Key} {Money(m.Value)}"))})");
Console.WriteLine(
    $"variance {Percent(variance.Data.Pct, "+0.0%;-0.0%")} vs " +
    $"{Percent(variance.Data.Threshold, "0%")} threshold");
Console.WriteLine($"citations {string.Join(", ", answer.Data.Citations)}");
Console.WriteLine();
Console.WriteLine("provenance (context.Related / context.Sources)");
foreach (var relation in first.Context.Relations(sourceId: answer.Id))
{
    var target = first.Context.Get(relation.TargetId);
    Console.WriteLine($"  {answer.DataType.Name} → {relation.RelationName} → {target?.DataType.Name ?? relation.TargetId}");
}
Console.WriteLine();
Console.WriteLine($"context sha256 {first.Hash}");
Console.WriteLine($"re-run         {(first.Hash == second.Hash ? "identical ✓" : "DIFFERENT")}");
Console.WriteLine($"outcome        {first.Outcome} (runs: {first.Runs}, iterations: {first.Iterations})");
if (first.Trace is { } trace)
{
    Console.WriteLine(
        $"trace          {trace.Spans.Count} spans · {trace.Generations.Count} generations · " +
        $"{trace.DurationMs.ToString("F1", CultureInfo.InvariantCulture)} ms");
}
