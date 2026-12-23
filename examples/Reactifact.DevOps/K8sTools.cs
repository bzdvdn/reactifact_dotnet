using System.ComponentModel;
using Reactifact.AI;

namespace Reactifact.DevOps;

/// <summary>
/// Tool methods exposed to a chat model: a [Tool] attribute is the C#
/// equivalent of Python's <c>@tool</c> decorator. Constructor injection keeps
/// the client dependency out of the model-facing JSON schema.
/// </summary>
public sealed class K8sTools(IK8sClient k8s)
{
    /// <summary>Reads pods in a namespace through the injected Kubernetes client.</summary>
    [Tool(
        Name = "kubectl_get",
        Description = "Get the state of Kubernetes pods in a namespace.",
        Group = "k8s",
        Tags = ["read-only"],
        Destructive = false,
        RequiresApproval = false)]
    public Task<K8sSnapshot> KubectlGetAsync(
        [Description("Resource kind, for example pods.")] string resource,
        [Description("Namespace to inspect.")] string namespaceName,
        CancellationToken cancellationToken = default) =>
        k8s.GetPodsAsync(namespaceName, cancellationToken).AsTask();

    /// <summary>Restart is destructive and asks for human approval (metadata for the policy layer).</summary>
    [Tool(
        Name = "kubectl_restart",
        Description = "Restart a deployment in a namespace (destructive).",
        Group = "k8s-mutating",
        Tags = ["mutating"],
        Destructive = true,
        RequiresApproval = true)]
    public Task<string> KubectlRestartAsync(
        [Description("Deployment name.")] string deployment,
        [Description("Namespace name.")] string namespaceName,
        [Injected] IK8sClient client,
        CancellationToken cancellationToken = default)
    {
        _ = client;
        return Task.FromResult($"restart {deployment} in {namespaceName}");
    }
}
