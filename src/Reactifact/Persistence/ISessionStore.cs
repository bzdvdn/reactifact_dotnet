namespace Reactifact;

/// <summary>Durable storage for named contexts (sessions).</summary>
public interface ISessionStore
{
    /// <summary>Saves the current context state under a session id, replacing any previous state.</summary>
    void Save(string sessionId, Context context);

    /// <summary>Loads a saved context, or returns null when the session does not exist.</summary>
    Context? Load(string sessionId);

    /// <summary>Deletes a saved session; returns true when it existed.</summary>
    bool Delete(string sessionId);

    /// <summary>Lists saved session ids in ordinal order.</summary>
    IReadOnlyList<string> List();
}
