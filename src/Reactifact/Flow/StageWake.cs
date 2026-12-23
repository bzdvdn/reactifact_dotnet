namespace Reactifact;

/// <summary>How a stage wakes up on artifacts that already exist when it starts.</summary>
public enum StageWake
{
    /// <summary>Wake on artifacts created or updated during this turn.</summary>
    Turn,

    /// <summary>Wake on every matching artifact currently in the context.</summary>
    Context,

    /// <summary>Wake only on pending events addressed to the stage.</summary>
    Events,
}
