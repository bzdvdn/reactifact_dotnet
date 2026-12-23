namespace Reactifact;

/// <summary>Transport-neutral kind of one chat stream frame.</summary>
public enum ChatEventKind
{
    /// <summary>Session start frame carrying the resolved session id.</summary>
    Session,

    /// <summary>Ephemeral progress/status announcement.</summary>
    Status,

    /// <summary>Tool lifecycle/status announcement.</summary>
    Tool,

    /// <summary>Terminal reply frame.</summary>
    Message,
}
