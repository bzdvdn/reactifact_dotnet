using System.Reflection;
using System.Text.Json;
namespace Reactifact.A2A;
/// <summary>Helpers for A2A wire models, default server hooks and result parsing.</summary>
public static class A2AHelpers
{
    /// <summary>Builds an agent reply message tied to a task/context.</summary>
    public static A2AMessage ReplyMessage(string text, string taskId, string contextId) =>
        A2AMessage.Agent(text, taskId, contextId);
    /// <summary>Builds a text artifact.</summary>
    public static A2AArtifact ArtifactFromText(string text, string artifactId, string name = "result") =>
        new() { ArtifactId = artifactId, Name = name, Parts = [A2APart.TextPart(text)] };
    /// <summary>Default server hook: seeds a <see cref="A2AUserMessage"/> artifact.</summary>
    public static string DefaultCreateMessage(Context context, string text) =>
        context.Create(new A2AUserMessage(text)).Id;
    /// <summary>Default server hook: last artifact with a non-empty string <c>Text</c> property.</summary>
    public static string DefaultReply(Context context, string seedId)
    {
        foreach (var artifact in context.ListAll().Reverse())
        {
            var text = artifact.Data.GetType().GetProperty("Text", BindingFlags.Public | BindingFlags.Instance)?.GetValue(artifact.Data) as string;
            if (!string.IsNullOrEmpty(text)) return text;
        }
        return "";
    }
    /// <summary>Extracts reply text from a Task (status message or artifacts) or Message.</summary>
    public static string ReplyText(object result) => result switch
    {
        A2AMessage message => message.Text,
        A2ATask { Status.Message: { Text.Length: > 0 } status } => status.Text,
        A2ATask task => string.Join("\n", task.Artifacts.SelectMany(a => a.Parts).Select(p => p.AsText())),
        _ => "",
    };
    /// <summary>Parses a JSON result element into Task, Message or raw element.</summary>
    public static object ParseResult(JsonElement result)
    {
        if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("kind", out var kind))
        {
            var kindName = kind.GetString();
            if (kindName == "task") return result.Deserialize<A2ATask>(JsonDefaults.Options)!;
            if (kindName == "message") return result.Deserialize<A2AMessage>(JsonDefaults.Options)!;
        }
        return result.Clone();
    }
}
