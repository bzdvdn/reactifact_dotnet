namespace Reactifact;

/// <summary>Convenience helpers for building node input binding dictionaries.</summary>
public static class Inputs
{
    /// <summary>
    /// Builds an input binding dictionary from name/source pairs, for example
    /// <c>Inputs.Of(("question", question), ("tables", tables.Many().Readonly()))</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, Port> Of(params (string Name, Port Source)[] bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        var result = new Dictionary<string, Port>(bindings.Length, StringComparer.Ordinal);
        foreach (var (name, source) in bindings)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(source);
            if (!result.TryAdd(name, source))
            {
                throw new ArgumentException($"duplicate input binding name '{name}'", nameof(bindings));
            }
        }
        return result;
    }
}
