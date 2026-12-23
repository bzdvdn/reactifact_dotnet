namespace Reactifact;

/// <summary>One member port of a join group with its key selector.</summary>
internal sealed class JoinMember(Func<object, string?> key)
{
    public Func<object, string?> Key { get; } = key;
    public Port Port { get; set; } = null!;
}
