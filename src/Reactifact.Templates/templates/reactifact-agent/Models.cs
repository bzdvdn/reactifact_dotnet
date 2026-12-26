namespace ReactifactAgentTemplate;

/// <summary>Input artifact for the sample agent.</summary>
public sealed record Question(string Text);

/// <summary>Output artifact produced by the sample node.</summary>
public sealed record Answer(string Text);
