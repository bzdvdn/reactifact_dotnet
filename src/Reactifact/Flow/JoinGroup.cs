namespace Reactifact;

/// <summary>Internal description of one correlated join group.</summary>
internal sealed class JoinGroup(int id, bool debounce, JoinDuplicatePolicy? onDuplicate = null)
{
    public int Id { get; } = id;
    public bool Debounce { get; } = debounce;
    public JoinDuplicatePolicy OnDuplicate { get; } = onDuplicate ?? JoinDuplicatePolicy.Error;
    public List<JoinMember> Members { get; } = [];
}
