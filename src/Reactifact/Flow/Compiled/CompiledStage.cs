namespace Reactifact;

/// <summary>Compiled execution stage with its nodes and wake policy.</summary>
internal sealed class CompiledStage(
    string name,
    bool reopen,
    StageWake wake,
    IReadOnlyList<CompiledNode> nodes)
{
    public string Name { get; } = name;
    public bool Reopen { get; } = reopen;
    public StageWake Wake { get; } = wake;
    public IReadOnlyList<CompiledNode> Nodes { get; } = nodes;
}
