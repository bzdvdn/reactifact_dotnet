namespace Reactifact.DevOps;

/// <summary>Memory step: enqueue a bounded report summary as an idempotent outbox action.</summary>
internal static class DevOpsMemoryStep
{
    [Node]
    public static NodeOutput<MemoryWritePayload> Run(
        ArtifactEvent? trigger,
        IReadOnlyContext context,
        IArtifact report,
        RuntimeResources resources)
    {
        var artifact = trigger is null ? report : context.Get(trigger.ArtifactId) ?? report;
        if (artifact.Data is not IDomainReport domainReport)
        {
            return NodeOutput<MemoryWritePayload>.None;
        }
        var store = resources.TryGet<MemoryStore>();
        if (store is null || string.IsNullOrWhiteSpace(domainReport.Text) || domainReport.Text.Length == 0)
        {
            return NodeOutput<MemoryWritePayload>.None;
        }
        var user = string.IsNullOrEmpty(domainReport.QueryId) ? null : context.Get<UserMsg>(domainReport.QueryId)?.Data;
        var system = artifact.DataType.Name.Replace("Report", "", StringComparison.Ordinal).ToLowerInvariant();
        var key = $"report:{artifact.Id}";
        var text = domainReport.Text.Length > 800 ? domainReport.Text[..800] : domainReport.Text;
        var payload = new MemoryWritePayload
        {
            Key = key,
            Text = text,
            Kind = "summary",
            Tags = new Dictionary<string, string> { ["kind"] = "report", ["system"] = system },
            TtlSeconds = 90 * 24 * 3600,
            SourceSession = user?.SessionId ?? "",
            SourceArtifact = artifact.Id,
            SourceVersion = artifact.Version,
            DataType = ArtifactTypes.IdOf(artifact.DataType),
        };
        return NodeOutput<MemoryWritePayload>.Outbox(
            payload,
            "memory:" + key,
            MemoryStore.MemoryAction,
            "action:memory:" + key);
    }
}
