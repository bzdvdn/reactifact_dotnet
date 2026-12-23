namespace Reactifact.DevOps;

/// <summary>External Kubernetes API used by the k8s specialist.</summary>
public interface IK8sClient
{
    /// <summary>Returns a snapshot of pods in a namespace.</summary>
    ValueTask<K8sSnapshot> GetPodsAsync(string namespaceName, CancellationToken cancellationToken);
}

/// <summary>External GitLab API used by the gitlab specialist.</summary>
public interface IGitLabClient
{
    /// <summary>Returns a pipeline snapshot for a project.</summary>
    ValueTask<GitLabSnapshot> GetPipelineAsync(string project, CancellationToken cancellationToken);
}

/// <summary>External Ansible runner used by the ansible specialist.</summary>
public interface IAnsibleClient
{
    /// <summary>Returns the last failed task for an inventory.</summary>
    ValueTask<AnsibleSnapshot> GetLastFailureAsync(string inventory, CancellationToken cancellationToken);
}

/// <summary>Kubernetes snapshot returned by a client.</summary>
public sealed record K8sSnapshot(string Namespace, string Summary);

/// <summary>GitLab pipeline snapshot returned by a client.</summary>
public sealed record GitLabSnapshot(string Project, string Summary);

/// <summary>Ansible snapshot returned by a client.</summary>
public sealed record AnsibleSnapshot(string Inventory, string Summary);

/// <summary>Deterministic fake Kubernetes client used by the example and tests.</summary>
public sealed class FakeK8sClient : IK8sClient
{
    /// <inheritdoc />
    public ValueTask<K8sSnapshot> GetPodsAsync(string namespaceName, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new K8sSnapshot(namespaceName, $"3 pods CrashLoopBackOff in {namespaceName}"));
}

/// <summary>Deterministic fake GitLab client used by the example and tests.</summary>
public sealed class FakeGitLabClient : IGitLabClient
{
    /// <inheritdoc />
    public ValueTask<GitLabSnapshot> GetPipelineAsync(string project, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new GitLabSnapshot(project, $"pipeline #128 failed on main in {project}"));
}

/// <summary>Deterministic fake Ansible client used by the example and tests.</summary>
public sealed class FakeAnsibleClient : IAnsibleClient
{
    /// <inheritdoc />
    public ValueTask<AnsibleSnapshot> GetLastFailureAsync(string inventory, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new AnsibleSnapshot(inventory, $"deploy.yml failed at task restart-api in {inventory}"));
}
