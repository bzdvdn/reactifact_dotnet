namespace Reactifact.DevOps;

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
