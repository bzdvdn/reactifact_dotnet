namespace Reactifact;

/// <summary>Focused authorization collaborator injected into nodes and services.</summary>
public sealed class Access
{
    private readonly IAuthorizer? _authorizer;
    private readonly Principal? _principal;

    /// <summary>Creates an access helper over an optional authorizer and principal.</summary>
    /// <param name="authorizer">Policy; null allows everything.</param>
    /// <param name="principal">Acting principal.</param>
    public Access(IAuthorizer? authorizer, Principal? principal = null)
    {
        _authorizer = authorizer;
        _principal = principal;
    }

    /// <summary>Acting principal, when configured.</summary>
    public Principal? Principal => _principal;

    /// <summary>Whether the current principal may perform the action on the resource.</summary>
    public bool Can(string action, string resource) =>
        _authorizer is null || _authorizer.Authorize(_principal, action, resource);

    /// <summary>Throws <see cref="AuthorizationError"/> when the action is denied.</summary>
    public void Require(string action, string resource)
    {
        if (!Can(action, resource))
        {
            throw new AuthorizationError(action, resource, _principal);
        }
    }
}
