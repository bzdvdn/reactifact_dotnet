namespace Reactifact.Sandbox;

/// <summary>E2B-compatible remote sandbox constraints.</summary>
public sealed class E2BSandboxPolicy : SandboxPolicy
{
    private string _template = "base";

    /// <summary>E2B template name (default <c>base</c>).</summary>
    public string Template
    {
        get => _template;
        init
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentOutOfRangeException(nameof(Template), "template must be non-empty");
            }
            _template = value;
        }
    }
}
