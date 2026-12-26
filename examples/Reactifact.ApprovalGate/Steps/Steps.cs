namespace Reactifact.ApprovalGateExample;

/// <summary>Typed steps for the approval-gate flow.</summary>
internal static class ApprovalGateSteps
{
    [Node]
    public static NodeOutput<Deployment> Ask(Artifact<Request> request, Human<Deployment> human) =>
        human.Ask<Approval>(
            $"Deploy '{request.Data.Text}' to production?",
            QuestionKind.Approval,
            id: $"ask:{request.Data.Text}");

    [Node]
    public static NodeOutput<Deployment> Decide(Artifact<Approval> approval, Artifact<Request> request)
    {
        if (!approval.Data.Allows)
        {
            return NodeOutput<Deployment>.None;
        }
        var text = request.Data.Text;
        return NodeOutput.Create(
            new Deployment($"deployed '{text}'"),
            id: $"deployment:{text}");
    }
}
