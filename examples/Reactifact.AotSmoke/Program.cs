using Reactifact;

var flow = new Flow("aot-smoke");
var seed = flow.Input<Seed>();
var answer = flow.Node<Answer>(
    "answer",
    (Delegate)(Func<Seed, Answer>)SmokeNode.Build,
    Inputs.Of(("seed", seed)));
flow.Output(answer);

var result = await flow.BuildApplication().RunAsync(new Seed("aot"));
var text = result.Require<Answer>().Data.Text;
if (!string.Equals(text, "AOT", StringComparison.Ordinal))
{
    Console.Error.WriteLine($"unexpected answer: {text}");
    return 1;
}
ArtifactTypes.Register<Seed>();
ArtifactTypes.Register<Answer>();
Console.WriteLine($"aot-smoke ok: {text} ({result.Hash[..12]})");
return 0;

public sealed record Seed(string Text);

public sealed record Answer(string Text);

public static class SmokeNode
{
    [Node]
    public static Answer Build(Seed seed) => new(seed.Text.ToUpperInvariant());
}
