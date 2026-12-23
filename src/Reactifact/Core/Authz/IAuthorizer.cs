namespace Reactifact;

/// <summary>Capability-based permission decision for one principal/action/resource triple.</summary>
public interface IAuthorizer
{
    /// <summary>Returns true when the principal may perform the action on the resource.</summary>
    bool Authorize(Principal? principal, string action, string resource);
}
