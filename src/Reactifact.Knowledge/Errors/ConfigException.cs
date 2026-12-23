namespace Reactifact.Knowledge;

/// <summary>Raised when a knowledge pipeline configuration or argument is invalid.</summary>
public sealed class ConfigException : KnowledgeException
{
    /// <summary>Creates a configuration exception.</summary>
    public ConfigException(string message) : base(message) { }
}
