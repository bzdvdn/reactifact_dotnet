using System.Text.Json.Serialization;
using Reactifact;

JsonDefaults.AddTypeInfoResolver(AotJsonContext.Default);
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
var json = ContextSerializer.ToJson(result.Context);
var restored = ContextSerializer.FromJson(json);
if (!string.Equals(ContextHashing.ContextHash(restored), result.Hash, StringComparison.Ordinal))
{
    Console.Error.WriteLine("context snapshot round-trip changed the hash");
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

[JsonSerializable(typeof(ContextSnapshot))]
[JsonSerializable(typeof(Seed))]
[JsonSerializable(typeof(Answer))]
internal partial class AotJsonContext : JsonSerializerContext
{
}
