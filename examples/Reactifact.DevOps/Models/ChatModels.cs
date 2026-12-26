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

/// <summary>Structured router decision.</summary>
public sealed record RouteDecision(string Target = "none");
