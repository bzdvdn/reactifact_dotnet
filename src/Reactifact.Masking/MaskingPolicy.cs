using Reactifact.AI;

namespace Reactifact.Masking;

/// <summary>What to do with a detected kind and which message roles are masked.</summary>
public sealed class MaskingPolicy
{
    private readonly Dictionary<string, MaskAction> _actions;

    /// <summary>Creates a policy.</summary>
    /// <param name="defaultAction">Action for kinds without an explicit entry (default Mask).</param>
    /// <param name="actions">Optional per-kind actions.</param>
    /// <param name="roles">Message roles to mask; defaults to User, Assistant and Tool.</param>
    /// <param name="maxPlaceholders">Maximum unique placeholders per request (default 50 000).</param>
    public MaskingPolicy(
        MaskAction defaultAction = MaskAction.Mask,
        IReadOnlyDictionary<string, MaskAction>? actions = null,
        IReadOnlySet<LLMRole>? roles = null,
        int maxPlaceholders = 50_000)
    {
        if (maxPlaceholders < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxPlaceholders), "maxPlaceholders must be positive");
        }
        DefaultAction = defaultAction;
        _actions = actions is null
            ? new Dictionary<string, MaskAction>(StringComparer.Ordinal)
            : new Dictionary<string, MaskAction>(actions, StringComparer.Ordinal);
        Roles = roles ?? new HashSet<LLMRole> { LLMRole.User, LLMRole.Assistant, LLMRole.Tool };
        MaxPlaceholders = maxPlaceholders;
    }

    /// <summary>Action for kinds without an explicit entry.</summary>
    public MaskAction DefaultAction { get; }

    /// <summary>Message roles whose contents are masked.</summary>
    public IReadOnlySet<LLMRole> Roles { get; }

    /// <summary>Maximum unique placeholders per request.</summary>
    public int MaxPlaceholders { get; }

    /// <summary>Per-kind actions.</summary>
    public IReadOnlyDictionary<string, MaskAction> Actions => _actions;

    /// <summary>Returns the action for a detected kind.</summary>
    public MaskAction ActionFor(string kind) =>
        _actions.TryGetValue(kind, out var action) ? action : DefaultAction;
}
