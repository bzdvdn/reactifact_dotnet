namespace ReactifactWebTemplate;

/// <summary>Input artifact for the sample web agent.</summary>
public sealed record Question(string Text);

/// <summary>Output artifact produced by the sample node.</summary>
public sealed record Answer(string Text);
