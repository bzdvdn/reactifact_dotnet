namespace Reactifact;

/// <summary>Lifecycle event a port selects.</summary>
public enum PortEvent
{
    /// <summary>Wake on artifact creation.</summary>
    Created,

    /// <summary>Wake on artifact updates.</summary>
    Updated,

    /// <summary>Wake on creation and updates.</summary>
    Changed,

    /// <summary>Wake on artifact deletion.</summary>
    Deleted,
}
