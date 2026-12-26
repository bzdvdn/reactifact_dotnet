namespace Reactifact.DevOps;

/// <summary>Adapts an injected <see cref="Progress"/> to <see cref="IProgress{T}"/> for domain helpers.</summary>
internal sealed class AgentProgress(Progress progress) : IProgress<string>
{
    public void Report(string value) => progress.Report(value, ProgressKind.Agent);
}
