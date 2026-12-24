using System.Reflection;
namespace Reactifact.A2A;
/// <summary>Mounts a remote A2A agent as a native Flow node with HITL resume support.</summary>
public static class A2ARemoteExtensions
{
    /// <summary>
    /// Adds a node that sends <typeparamref name="TSource"/> to a remote A2A
    /// agent and creates <typeparamref name="TOutput"/> from the reply. A remote
    /// <c>input-required</c> task becomes a PendingQuestion with a2a notes and
    /// resumes the same remote task after the human answers.
    /// </summary>
    public static NodeHandle<TOutput> AddRemoteAgent<TSource, TOutput>(
        this Flow flow,
        string name,
        Port<TSource> source,
        A2AClient client,
        Func<TSource, string>? messageOf = null,
        Func<string, TSource, TOutput>? buildOutput = null)
    {
        ArgumentNullException.ThrowIfNull(flow);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(client);
        var pendingPort = flow.Watch<PendingQuestion>()
            .Where(question => question.Status == QuestionStatus.Answered &&
                               ReadNote(question.Notes, "a2a_agent") == name)
            .Debounce()
            .Optional();
        var node = flow.Node<TOutput>(
            name,
            async ctx =>
            {
                var pending = ctx.Trigger?.ArtifactType == typeof(PendingQuestion)
                    ? ctx.Context.Get<PendingQuestion>(ctx.Trigger.ArtifactId)?.Data
                    : null;
                TSource sourceData;
                object result;
                if (pending is not null)
                {
                    var notes = pending.Notes ?? new Dictionary<string, object?>();
                    var answerText = ReadAnswer(pending.Resolution);
                    var taskId = ReadNote(notes, "a2a_task_id");
                    var contextId = ReadNote(notes, "a2a_context_id");
                    var inputId = ReadNote(notes, "a2a_input_id");
                    var sourceArtifact = inputId.Length > 0 ? ctx.Context.Get(inputId) : null;
                    sourceData = sourceArtifact is Artifact<TSource> typed ? typed.Data : ctx.Get<TSource>("source").Data;
                    result = await client.SendAsync(answerText, taskId, contextId, cancellationToken: ctx.CancellationToken).ConfigureAwait(false);
                }
                else
                {
                    var sourceArtifact = ctx.Get<TSource>("source");
                    sourceData = sourceArtifact.Data;
                    var text = messageOf is not null ? messageOf(sourceData) : DefaultMessageOf(sourceData);
                    result = await client.SendAsync(text, cancellationToken: ctx.CancellationToken).ConfigureAwait(false);
                }
                if (result is A2ATask { Status.State: "input-required" } waiting)
                {
                    var questionText = waiting.Status.Message?.Text;
                    if (string.IsNullOrWhiteSpace(questionText)) questionText = "The remote agent needs more input.";
                    var inputId = pending is not null
                        ? ReadNote(pending.Notes, "a2a_input_id")
                        : ctx.Trigger?.ArtifactId ?? "";
                    return ctx.Ask<string>(
                        questionText,
                        QuestionKind.Clarify,
                        notes: new Dictionary<string, object?>
                        {
                            ["a2a_agent"] = name,
                            ["a2a_task_id"] = waiting.Id,
                            ["a2a_context_id"] = waiting.ContextId,
                            ["a2a_input_id"] = inputId,
                        },
                        id: $"a2a:{name}:{waiting.Id}:{ctx.Context.Version}");
                }
                var reply = A2AHelpers.ReplyText(result);
                var output = buildOutput is not null
                    ? buildOutput(reply, sourceData)
                    : DefaultBuild<TOutput>(reply);
                var inputArtifact = ctx.Trigger?.ArtifactType == typeof(PendingQuestion)
                    ? ctx.Get<TSource>("source")
                    : ctx.Get<TSource>("source");
                return NodeOutput.Create(
                    output,
                    links: [new ProvenanceLink(Relations.DerivedFrom, inputArtifact.Id)]);
            },
            Inputs.Of(("source", source), ("pending", pendingPort)),
            provenance: null);
        return node;
    }

    private static string DefaultMessageOf<TSource>(TSource data)
    {
        if (data is null) return "";
        var text = data.GetType().GetProperty("Text", BindingFlags.Public | BindingFlags.Instance)?.GetValue(data) as string;
        return text ?? data.ToString() ?? "";
    }

    private static TOutput DefaultBuild<TOutput>(string text)
    {
        var constructor = typeof(TOutput).GetConstructor([typeof(string)]);
        if (constructor is null)
        {
            throw new InvalidOperationException($"type {typeof(TOutput).Name} has no single-string constructor; pass buildOutput");
        }
        return (TOutput)constructor.Invoke([text]);
    }

    private static string ReadNote(IReadOnlyDictionary<string, object?>? notes, string key)
    {
        if (notes is null || !notes.TryGetValue(key, out var raw) || raw is null) return "";
        return raw switch
        {
            string text => text,
            System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.String } element => element.GetString() ?? "",
            _ => raw.ToString() ?? "",
        };
    }

    private static string ReadAnswer(object? resolution) => resolution switch
    {
        string text => text,
        System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.String } element => element.GetString() ?? "",
        System.Text.Json.JsonElement element => element.ToString(),
        _ => resolution?.ToString() ?? "",
    };
}
