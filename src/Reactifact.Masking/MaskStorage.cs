namespace Reactifact.Masking;

/// <summary>Storage backend for <see cref="DictionaryDetector"/> terms.</summary>
public enum MaskStorage
{
    /// <summary>Keep terms in a compact in-process dictionary.</summary>
    Memory,

    /// <summary>Store terms in a SQLite database file or <c>:memory:</c> connection.</summary>
    Sqlite,
}
