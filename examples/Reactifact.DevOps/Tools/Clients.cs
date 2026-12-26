using System.Collections.Concurrent;

namespace Reactifact.DevOps;

/// <summary>External Kubernetes API used by the k8s specialist.</summary>
public interface IK8sClient
{
    /// <summary>Reads a resource snapshot (pods, deployments, logs) in a namespace.</summary>
    ValueTask<K8sSnapshot> GetAsync(string resource, string @namespace, CancellationToken cancellationToken);

    /// <summary>Requests a deployment restart.</summary>
    ValueTask<RestartResult> RestartAsync(string deployment, string @namespace, CancellationToken cancellationToken);
}

/// <summary>External GitLab API used by the gitlab specialist.</summary>
public interface IGitLabClient
{
    /// <summary>Searches merge requests and commits in a project.</summary>
    ValueTask<MergeRequests> SearchAsync(string query, string project, CancellationToken cancellationToken);

    /// <summary>Returns the latest pipeline state for a project.</summary>
    ValueTask<PipelineState> PipelineAsync(string project, CancellationToken cancellationToken);
}

/// <summary>External Ansible runner used by the ansible specialist.</summary>
public interface IAnsibleClient
{
    /// <summary>Runs a read-only dry-run for a role.</summary>
    ValueTask<PlayRecap> DryRunAsync(string playbook, string hosts, string role, CancellationToken cancellationToken);
}

/// <summary>Call counters for the simulated DevOps clients (tests and observation).</summary>
public static class DevOpsCalls
{
    /// <summary>Thread-safe call counts keyed by tool name.</summary>
    public static ConcurrentDictionary<string, int> Counts { get; } = new(StringComparer.Ordinal);

    /// <summary>Clears all call counters.</summary>
    public static void Clear() => Counts.Clear();

    /// <summary>Increments and returns the call count for one tool.</summary>
    public static int Increment(string name) => Counts.AddOrUpdate(name, 1, (_, value) => value + 1);

    /// <summary>Returns the current call count for one tool.</summary>
    public static int Count(string name) => Counts.TryGetValue(name, out var value) ? value : 0;
}

/// <summary>Simulated Kubernetes API client with deterministic pod/log data.</summary>
public sealed class FakeK8sClient : IK8sClient
{
    /// <inheritdoc />
    public ValueTask<K8sSnapshot> GetAsync(string resource, string @namespace, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DevOpsCalls.Increment("kubectl_get");
        var target = resource.ToLowerInvariant();
        if (target.Contains("log", StringComparison.Ordinal) ||
            target.Contains("describe", StringComparison.Ordinal) ||
            target.Contains("worker-2f1", StringComparison.Ordinal))
        {
            var pod = new PodState(
                "worker-2f1",
                @namespace,
                "CrashLoopBackOff",
                Restarts: 3,
                LastState: "Terminated (OOMKilled)",
                Reason: "Back-off restarting failed container")
            {
                Events =
                [
                    "Warning BackOff: Back-off restarting failed container",
                    "Normal Pulled: Container image already present",
                ],
            };
            return ValueTask.FromResult(new K8sSnapshot(@namespace, resource,
                "worker-2f1 keeps restarting after OOMKilled")
            { Pods = [pod] });
        }
        if (target.Contains("pod", StringComparison.Ordinal))
        {
            return ValueTask.FromResult(new K8sSnapshot(@namespace, resource,
                "2 pods: 1 Running, 1 CrashLoopBackOff")
            {
                Pods =
                [
                    new PodState("api-7c9d", @namespace, "Running"),
                    new PodState("worker-2f1", @namespace, "CrashLoopBackOff", Restarts: 3),
                ],
            });
        }
        return ValueTask.FromResult(new K8sSnapshot(@namespace, resource,
            $"{resource} is ready: 3 replicas, stable"));
    }

    /// <inheritdoc />
    public ValueTask<RestartResult> RestartAsync(string deployment, string @namespace, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DevOpsCalls.Increment("kubectl_restart");
        return ValueTask.FromResult(new RestartResult(deployment, @namespace, "requested",
            $"rollout restart requested for {deployment}/{@namespace}; a new ReplicaSet will roll out"));
    }
}

/// <summary>Simulated GitLab API client.</summary>
public sealed class FakeGitLabClient : IGitLabClient
{
    /// <inheritdoc />
    public ValueTask<MergeRequests> SearchAsync(string query, string project, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DevOpsCalls.Increment("gitlab_search");
        return ValueTask.FromResult(new MergeRequests(project, query)
        {
            Items =
            [
                new MergeRequest("!1842", "fix payments timeout", "merged"),
                new MergeRequest("!1901", "add rate-limit to api", "open"),
            ],
        });
    }

    /// <inheritdoc />
    public ValueTask<PipelineState> PipelineAsync(string project, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DevOpsCalls.Increment("gitlab_pipeline");
        return ValueTask.FromResult(new PipelineState(project, "#4821", "failed", "deploy", "kubectl-apply"));
    }
}

/// <summary>Simulated Ansible runner (read-only dry-run).</summary>
public sealed class FakeAnsibleClient : IAnsibleClient
{
    /// <inheritdoc />
    public ValueTask<PlayRecap> DryRunAsync(string playbook, string hosts, string role, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DevOpsCalls.Increment("ansible_run");
        return ValueTask.FromResult(new PlayRecap(playbook, role, hosts, Ok: 7, Changed: 1, Failed: 1));
    }
}
