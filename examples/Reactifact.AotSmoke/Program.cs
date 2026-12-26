using Reactifact;

ArtifactTypes.Register<Seed>();
ArtifactTypes.Register<Answer>();
var flow = new Flow("aot-smoke");
var seed = flow.Input<Seed>();
Delegate compute = (Func<Seed, Answer>)SmokeNode.Build;
if (!NodeMethodRegistry.HasGeneratedBinder(compute))
{
    Console.Error.WriteLine("source-generated binder was not registered");
    return 1;
}
var answer = flow.Node<Answer>("answer", compute, Inputs.Of(("seed", seed)));
flow.Output(answer);

var result = await flow.BuildApplication().RunAsync(new Seed("aot"));
var text = result.Require<Answer>().Data.Text;
if (!string.Equals(text, "AOT", StringComparison.Ordinal))
{
    Console.Error.WriteLine($"unexpected answer: {text}");
    return 1;
}
Console.WriteLine($"aot-smoke ok: {text} ({result.Hash[..12]})");
return 0;

public sealed record Seed(string Text);

public sealed record Answer(string Text);

public static class SmokeNode
{
    [Node]
    public static Answer Build(Seed seed) => new(seed.Text.ToUpperInvariant());
}
