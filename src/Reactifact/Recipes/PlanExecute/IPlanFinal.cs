namespace Reactifact;

/// <summary>Final-answer metadata read by the plan-execute recipe.</summary>
public interface IPlanFinal
{
    /// <summary>Id of the goal artifact this answer completes.</summary>
    string GoalId { get; init; }
}
