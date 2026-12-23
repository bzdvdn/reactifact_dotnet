namespace Reactifact.AI;

/// <summary>
/// Metadata-driven default <see cref="IToolPolicy"/>: destructive or
/// approval-required tools require approval unless explicitly allowed.
/// </summary>
public sealed class DefaultToolPolicy : IToolPolicy
{
    private readonly Func<LLMTool, LLMToolCall, bool>? _authorize;

    /// <summary>Creates a default policy.</summary>
    /// <param name="allowDestructive">When true, destructive/approval-required tools are allowed.</param>
    /// <param name="requireApprovalForMutating">When true, destructive tools also require approval.</param>
    /// <param name="authorize">Optional authorization callback; returning false denies the call.</param>
    public DefaultToolPolicy(
        bool allowDestructive = false,
        bool requireApprovalForMutating = false,
        Func<LLMTool, LLMToolCall, bool>? authorize = null)
    {
        AllowDestructive = allowDestructive;
        RequireApprovalForMutating = requireApprovalForMutating;
        _authorize = authorize;
    }

    /// <summary>When true, destructive/approval-required tools are allowed.</summary>
    public bool AllowDestructive { get; }

    /// <summary>When true, destructive tools require approval even if otherwise allowed.</summary>
    public bool RequireApprovalForMutating { get; }

    /// <inheritdoc />
    public ValueTask<ToolPolicyDecision> EvaluateAsync(
        LLMTool tool,
        LLMToolCall call,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(call);
        cancellationToken.ThrowIfCancellationRequested();
        if (_authorize is not null && !_authorize(tool, call))
        {
            return ValueTask.FromResult(new ToolPolicyDecision(
                ToolPolicyAction.Deny,
                $"principal is not allowed to execute tool '{tool.Name}'",
                "FORBIDDEN",
                "default"));
        }
        var needsApproval =
            (tool.Destructive || tool.RequiresApproval) && !AllowDestructive ||
            RequireApprovalForMutating && tool.Destructive;
        if (needsApproval)
        {
            return ValueTask.FromResult(new ToolPolicyDecision(
                ToolPolicyAction.Approve,
                $"tool '{tool.Name}' requires approval",
                "APPROVAL_REQUIRED",
                "default"));
        }
        return ValueTask.FromResult(new ToolPolicyDecision(
            ToolPolicyAction.Allow, "", "ALLOWED", "default"));
    }
}
