namespace Reactifact.DevOps;

/// <summary>Chat input artifact carried across turns.</summary>
public sealed record UserMsg(string Text, string SessionId = "");

/// <summary>Chat output artifact (text, help, or access denial).</summary>
public sealed record ChatReply(string QueryId, string Text, string Kind = "text") : IRouteResult;

/// <summary>Common marker for routing results.</summary>
public interface IRouteResult;

/// <summary>Kubernetes question routed to the k8s specialist.</summary>
public sealed record K8sProblem(string Text, string QueryId = "") : IRouteResult;

/// <summary>GitLab question routed to the gitlab specialist.</summary>
public sealed record GitlabProblem(string Text, string QueryId = "") : IRouteResult;

/// <summary>Ansible question routed to the ansible specialist.</summary>
public sealed record AnsibleProblem(string Text, string QueryId = "") : IRouteResult;

/// <summary>One pod state returned by the fake Kubernetes client.</summary>
public sealed record PodState(
    string Name,
    string Namespace,
    string Status,
    int Restarts = 0,
    string LastState = "",
    string Reason = "")
{
    /// <summary>Pod events.</summary>
    public IReadOnlyList<string> Events { get; init; } = [];
}

/// <summary>Kubernetes snapshot returned by a client.</summary>
public sealed record K8sSnapshot(string Namespace, string Resource, string Summary)
{
    /// <summary>Pods included in the snapshot.</summary>
    public IReadOnlyList<PodState> Pods { get; init; } = [];
}

/// <summary>One GitLab merge request.</summary>
public sealed record MergeRequest(string Iid, string Title, string State);

/// <summary>GitLab search results.</summary>
public sealed record MergeRequests(string Project, string Query)
{
    /// <summary>Matching merge requests.</summary>
    public IReadOnlyList<MergeRequest> Items { get; init; } = [];
}

/// <summary>Latest GitLab pipeline state.</summary>
public sealed record PipelineState(string Project, string PipelineId, string Status, string Stage, string Job);

/// <summary>Ansible dry-run PLAY RECAP.</summary>
public sealed record PlayRecap(string Playbook, string Role, string Hosts, int Ok, int Changed, int Failed)
{
    /// <summary>Unreachable host count.</summary>
    public int Unreachable { get; init; }
}

/// <summary>Result of a deployment restart request.</summary>
public sealed record RestartResult(string Deployment, string Namespace, string Status, string Message);

/// <summary>Typed specialist report base marker.</summary>
public interface IDomainReport
{
    /// <summary>Message/query id this report answers.</summary>
    string QueryId { get; }

    /// <summary>Report text.</summary>
    string Text { get; }
}

/// <summary>Kubernetes specialist report.</summary>
public sealed record K8sReport(string QueryId = "", string Text = "") : IDomainReport;

/// <summary>GitLab specialist report.</summary>
public sealed record GitlabReport(string QueryId = "", string Text = "") : IDomainReport;

/// <summary>Ansible specialist report.</summary>
public sealed record AnsibleReport(string QueryId = "", string Text = "") : IDomainReport;

/// <summary>Structured router decision.</summary>
public sealed record RouteDecision(string Target = "none");

/// <summary>Free-form note used by the branch/merge demo.</summary>
public sealed record Note(string Text);

/// <summary>Barrier artifact emitted after branch reports are merged.</summary>
public sealed record MergeSignal;
