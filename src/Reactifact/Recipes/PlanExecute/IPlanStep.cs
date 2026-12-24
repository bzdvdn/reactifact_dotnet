namespace Reactifact;

/// <summary>Step metadata read by the plan-execute recipe.</summary>
public interface IPlanStep
{
    /// <summary>Id of the goal artifact this step belongs to.</summary>
    string GoalId { get; init; }

    /// <summary>Zero-based step index within its goal.</summary>
    int Index { get; init; }
}
