namespace Reactifact.AI;

/// <summary>Describes why a provider specification could not be built.</summary>
/// <param name="Reason">One of <see cref="ProviderErrorReasons"/> values.</param>
/// <param name="Exception">Underlying exception for <see cref="ProviderErrorReasons.BuildError"/>.</param>
public sealed record ProviderBuildError(string Reason, Exception? Exception = null);
