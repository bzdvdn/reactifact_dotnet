namespace Reactifact.DevOps;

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
