namespace Reactifact;

/// <summary>Applies an <see cref="IRedactor"/> to trace text fields.</summary>
internal static class TraceRedaction
{
    public static RunTrace Apply(RunTrace trace, IRedactor redactor) => trace with
    {
        Spans = trace.Spans.Select(span => span with
        {
            Reads = span.Reads.Select(reference => Redact(reference, redactor)).ToArray(),
            WriteRefs = span.WriteRefs.Select(reference => Redact(reference, redactor)).ToArray(),
            Error = Redact(span.Error, redactor),
            Operations = span.Operations.Select(operation => operation with
            {
                Error = Redact(operation.Error, redactor),
                Attributes = operation.Attributes.ToDictionary(
                    pair => pair.Key,
                    pair => RedactAttributeValue(pair.Value, redactor),
                    StringComparer.Ordinal),
            }).ToArray(),
        }).ToArray(),
        ToolCalls = trace.ToolCalls.Select(call => call with
        {
            Arguments = Redact(call.Arguments, redactor),
            Output = Redact(call.Output, redactor),
            Error = Redact(call.Error, redactor),
        }).ToArray(),
        LlmCalls = trace.LlmCalls.Select(call => call with
        {
            Messages = call.Messages.Select(message => message with
            {
                Content = Redact(message.Content, redactor),
            }).ToArray(),
            Response = Redact(call.Response, redactor),
            Reasoning = Redact(call.Reasoning, redactor),
            Error = Redact(call.Error, redactor),
        }).ToArray(),
    };

    private static ArtifactRef Redact(ArtifactRef reference, IRedactor redactor) =>
        string.IsNullOrEmpty(reference.Data)
            ? reference
            : reference with { Data = redactor.Redact(reference.Data!) };

    private static string? Redact(string? text, IRedactor redactor) =>
        text is null ? null : redactor.Redact(text);

    private static object? RedactAttributeValue(object? value, IRedactor redactor) => value switch
    {
        string text => redactor.Redact(text),
        IEnumerable<string> list => list.Select(redactor.Redact).ToArray(),
        IEnumerable<object?> objects => objects.Select(item => RedactAttributeValue(item, redactor)).ToArray(),
        _ => value,
    };
}
