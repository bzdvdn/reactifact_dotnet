namespace Reactifact;

/// <summary>Default history/state projection used when <see cref="ChatConfig.HistoryFactory"/> is not supplied.</summary>
internal static class ChatHistoryProjector
{
    public static object Empty(string sessionId) => new Dictionary<string, object?>
    {
        ["sessionId"] = sessionId,
        ["messages"] = Array.Empty<object>(),
        ["waiting"] = false,
        ["pendingQuestion"] = null,
        ["artifacts"] = Array.Empty<object>(),
    };

    public static object Default(Application application, string sessionId, Context context)
    {
        var inputTypes = application.Pipeline.InputTypes;
        var seedType = inputTypes.Count == 1 ? inputTypes[0] : null;
        var transcript = ChatTranscript.FromContext(context, seedType);
        var state = transcript.ToState();
        var artifacts = context.ListAll().Select(artifact => new Dictionary<string, object?>
        {
            ["id"] = artifact.Id,
            ["type"] = artifact.TypeId,
            ["version"] = artifact.Version,
            ["sha256"] = artifact.ContentHash,
            ["data"] = artifact.Data,
        }).ToArray();
        state["sessionId"] = sessionId;
        state["artifacts"] = artifacts;
        state["hash"] = ContextHashing.ContextHash(context);
        return state;
    }
}
