namespace Reactifact;

/// <summary>Deterministic, content-addressed artifact ids.</summary>
public static class AutoIds
{
    /// <summary>Builds an id from the payload type prefix and its content hash.</summary>
    public static string For(object data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return $"{ArtifactTypes.PrefixOf(data.GetType())}:{Hashing.ShortHash(data)}";
    }
}
