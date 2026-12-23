using Reactifact.AI;

namespace Reactifact.DevOps;

/// <summary>GitLab tool methods exposed to an agent chat model.</summary>
public sealed class GitLabTools(IGitLabClient gitlab)
{
    [Tool(Name = "gitlab_pipeline", Description = "Get the latest pipeline state for a GitLab project.", Group = "gitlab", Tags = ["read-only"])]
    public Task<GitLabSnapshot> PipelineAsync(
        string project,
        CancellationToken cancellationToken = default) =>
        gitlab.GetPipelineAsync(project, cancellationToken).AsTask();
}

/// <summary>Ansible tool methods exposed to an agent chat model.</summary>
public sealed class AnsibleTools(IAnsibleClient ansible)
{
    [Tool(Name = "ansible_last_failure", Description = "Get the last failed Ansible task in an inventory.", Group = "ansible", Tags = ["read-only"])]
    public Task<AnsibleSnapshot> LastFailureAsync(
        string inventory,
        CancellationToken cancellationToken = default) =>
        ansible.GetLastFailureAsync(inventory, cancellationToken).AsTask();
}
