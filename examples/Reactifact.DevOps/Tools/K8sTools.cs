using System.ComponentModel;
using Reactifact.AI;

namespace Reactifact.DevOps;

/// <summary>Kubernetes tools exposed to the k8s specialist agent.</summary>
public sealed class DevOpsK8sTools(IK8sClient k8s)
{
    /// <summary>Reads pods, deployments or logs in a namespace.</summary>
    [Tool(
        Name = "kubectl_get",
        Description = "Get the state of a k8s resource (pods, deployments, logs) in a namespace.",
        Group = "k8s",
        Tags = ["k8s", "read"],
        Title = "Get Kubernetes resource",
        Keywords = ["pods", "deployments", "logs", "kubernetes"],
        WhenToUse = "when inspecting Kubernetes resources or pod logs")]
    public Task<K8sSnapshot> KubectlGetAsync(
        [Description("Resource kind, for example pods or 'logs worker-2f1'.")] string resource,
        [Description("Namespace to inspect.")] string @namespace,
        CancellationToken cancellationToken = default) =>
        k8s.GetAsync(resource, @namespace, cancellationToken).AsTask();

    /// <summary>Restarts a deployment; destructive and approval-gated.</summary>
    [Tool(
        Name = "kubectl_restart",
        Description = "Restart a deployment (destructive: the human is asked to approve it).",
        Group = "k8s",
        Tags = ["k8s", "mutating"],
        Title = "Restart deployment",
        Keywords = ["restart", "rollout", "deployment"],
        WhenToUse = "when explicitly asked to restart a Kubernetes deployment",
        Destructive = true,
        RequiresApproval = true,
        Mutating = true)]
    public Task<RestartResult> KubectlRestartAsync(
        [Description("Deployment name.")] string deployment,
        [Description("Namespace name.")] string @namespace,
        CancellationToken cancellationToken = default) =>
        k8s.RestartAsync(deployment, @namespace, cancellationToken).AsTask();
}
