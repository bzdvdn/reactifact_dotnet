namespace Reactifact.ChatExampleNamespace;

/// <summary>Typed steps for the echo chat flow.</summary>
internal static class ChatExampleSteps
{
    [Node]
    public static NodeOutput<ConversationMessage> Echo(Artifact<ConversationMessage> message)
    {
        var data = message.Data;
        return data.Role != "user"
            ? NodeOutput<ConversationMessage>.None
            : NodeOutput.Create(
                new ConversationMessage("assistant", $"[echo] {data.Text}", data.Turn),
                id: $"assistant:{data.Turn}:{data.Text.Length}");
    }
}
