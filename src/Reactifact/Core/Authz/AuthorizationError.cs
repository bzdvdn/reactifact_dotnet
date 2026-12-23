namespace Reactifact;

/// <summary>Raised when a principal may not perform an action on a resource.</summary>
public sealed class AuthorizationError : UnauthorizedAccessException
{
    /// <summary>Creates an authorization error.</summary>
    /// <param name="action">Denied action.</param>
    /// <param name="resource">Denied resource.</param>
    /// <param name="principal">Acting principal, when known.</param>
    public AuthorizationError(string action, string resource, Principal? principal = null)
        : base($"principal '{(principal is null ? "anonymous" : principal.Id)}' may not {action} '{resource}'")
    {
        Action = action;
        Resource = resource;
        Principal = principal;
    }

    /// <summary>Denied action.</summary>
    public string Action { get; }

    /// <summary>Denied resource.</summary>
    public string Resource { get; }

    /// <summary>Acting principal, when known.</summary>
    public Principal? Principal { get; }
}
