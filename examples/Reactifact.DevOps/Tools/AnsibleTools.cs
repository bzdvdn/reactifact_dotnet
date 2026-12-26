using System.ComponentModel;
using Reactifact.AI;

namespace Reactifact.DevOps;

/// <summary>Ansible tools exposed to the ansible specialist agent.</summary>
public sealed class DevOpsAnsibleTools(IAnsibleClient ansible)
{
    /// <summary>Runs a read-only ansible playbook dry-run.</summary>
    [Tool(
        Name = "ansible_run",
        Description = "Simulate running ansible-playbook (read-only dry-run) for a role.",
        Group = "ansible",
        Tags = ["ansible", "read"],
        Title = "Ansible dry-run",
        Keywords = ["playbook", "inventory", "dry-run"],
        WhenToUse = "when checking an Ansible role with a read-only dry-run")]
    public Task<PlayRecap> AnsibleRunAsync(
        [Description("Playbook file.")] string playbook,
        [Description("Host pattern or inventory.")] string hosts,
        [Description("Role name.")] string role,
        CancellationToken cancellationToken = default) =>
        ansible.DryRunAsync(playbook, hosts, role, cancellationToken).AsTask();
}
