namespace Reactifact.DevOps;

/// <summary>Render step: any specialist report becomes the terminal chat reply.</summary>
internal static class DevOpsRenderStep
{
    [Node]
    public static ChatReply Run(
        ArtifactEvent? trigger,
        IReadOnlyContext context,
        IArtifact report)
    {
        var artifact = trigger is null ? report : context.Get(trigger.ArtifactId) ?? report;
        var domainReport = artifact.Data as IDomainReport;
        return domainReport is null
            ? new ChatReply("", DevOpsPrompts.CouldNotDecide)
            : new ChatReply(domainReport.QueryId, domainReport.Text);
    }
}
