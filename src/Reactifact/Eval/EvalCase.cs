namespace Reactifact;

/// <summary>One dataset example: identifier, input value and expected output.</summary>
/// <param name="Id">Unique case id inside the dataset.</param>
/// <param name="Input">Input passed to the scenario configuration.</param>
/// <param name="Expected">Expected output compared by the metric.</param>
public sealed record EvalCase<TInput, TExpected>(string Id, TInput Input, TExpected Expected);
