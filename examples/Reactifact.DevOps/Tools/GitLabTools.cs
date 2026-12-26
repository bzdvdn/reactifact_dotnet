using System.ComponentModel;
using Reactifact.AI;

namespace Reactifact.DevOps;

/// <summary>GitLab tools exposed to the gitlab specialist agent.</summary>
public sealed class DevOpsGitLabTools(IGitLabClient gitlab)
{
    /// <summary>Searches merge requests and commits.</summary>
    [Tool(
        Name = "gitlab_search",
        Description = "Find MRs and commits by text in a GitLab repository.",
        Group = "gitlab",
        Tags = ["gitlab", "read"],
        Title = "Search GitLab",
        Keywords = ["mr", "merge request", "commit"],
        WhenToUse = "when searching merge requests or commits")]
    public Task<MergeRequests> GitLabSearchAsync(
        [Description("Search query.")] string query,
        [Description("GitLab project path or id.")] string project,
        CancellationToken cancellationToken = default) =>
        gitlab.SearchAsync(query, project, cancellationToken).AsTask();

    /// <summary>Returns the latest CI pipeline status.</summary>
    [Tool(
        Name = "gitlab_pipeline",
        Description = "Status of the latest CI pipeline of a GitLab repository.",
        Group = "gitlab",
        Tags = ["gitlab", "read"],
        Title = "GitLab pipeline status",
        Keywords = ["ci", "pipeline", "job"],
        WhenToUse = "when checking the latest GitLab CI pipeline")]
    public Task<PipelineState> GitLabPipelineAsync(
        [Description("GitLab project path or id.")] string project,
        CancellationToken cancellationToken = default) =>
        gitlab.PipelineAsync(project, cancellationToken).AsTask();
}
