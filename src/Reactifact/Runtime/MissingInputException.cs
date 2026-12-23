namespace Reactifact;

/// <summary>Thrown when a node asks for a required input that was not resolved.</summary>
/// <param name="node">Name of the node.</param>
/// <param name="input">Binding name of the missing input.</param>
/// <param name="expected">CLR type the node expected.</param>
public sealed class MissingInputException(string node, string input, Type expected)
    : Exception($"node '{node}': required input '{input}' of type {expected.Name} is missing")
{
    /// <summary>Name of the node.</summary>
    public string Node { get; } = node;

    /// <summary>Binding name of the missing input.</summary>
    public string Input { get; } = input;

    /// <summary>CLR type the node expected.</summary>
    public Type Expected { get; } = expected;
}
