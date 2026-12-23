namespace Reactifact;

/// <summary>Internal description of one correlated join group.</summary>
internal sealed class JoinGroup(int id, bool debounce)
{
    public int Id { get; } = id;
    public bool Debounce { get; } = debounce;
    public List<JoinMember> Members { get; } = [];
}
